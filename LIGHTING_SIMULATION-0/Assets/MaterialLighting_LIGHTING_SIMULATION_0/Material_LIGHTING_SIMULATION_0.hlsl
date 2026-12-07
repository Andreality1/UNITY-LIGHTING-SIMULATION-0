// Material_LIGHTING_SIMULATION_0.hlsl
// LIGHTING_SIMULATION_0: reusable material models (no scene code here). #include it in any compute shader:
// the standalone lighting simulation (CompuLight_LIGHTING_SIMULATION_0.compute) now, the mouse sensor shader later.
// The C# twin is MaterialMath_LIGHTING_SIMULATION_0.cs: same formulas, used by the material assets to precompute
// the tables below. A change of a formula here must be made there too.
//
// Data (filled by the C# renderer from the material asset files):
//   _LS_Materials        one LSMaterial per material asset in use
//   _LS_MaterialTables   per material: E1, Es, Cn (LS_TABLE_SIZE each), at cos(angle) = k / (LS_TABLE_SIZE - 1),
//                        then 3 more slots used only by a coat layer (energy table per color)
//   _LS_Caps             capability values (emission, clearcoat) of the materials that use them
//
// Conventions
//   Directions are in the LOCAL frame of the surface point: z = surface normal.
//   v = toward the viewer, l = toward the light, both pointing AWAY from the surface (v.z > 0 and l.z > 0 above it).
//   LS_Eval returns the BRDF f(v, l) WITHOUT the cosine. Rendering uses f * l.z * incoming radiance.
//
// Archetype 0 - DIELECTRIC (plaster, chalk, matte wood, stone, painted walls)
//   Boundary (specular, colorless): GGX microfacets, Smith height-correlated shadowing, Fresnel from the index n
//     (F0 = ((n - 1) / (n + 1))^2 = 0.04 at n = 1.5, up to 100 % at grazing), plus the Kulla-Conty multiple-scattering
//     term so rough boundaries keep the light that bounces between microfacets. Es(mu) = its directional albedo.
//   Body (diffuse): light enters with (1 - Es(mu_l)), scatters inside (EON rough-diffuse shape; Lambert when the diffuse
//     roughness is 0), leaves with (1 - Es(mu_v)) / n^2. The share fInt that the boundary sends back inside scatters again:
//     rho / (1 - rho fInt) (Saunderson correction at normal incidence). Cn(mu_v) Cn(mu_l) makes a white body send back
//     exactly the light it receives for any body roughness (Cn = 1 for Lambert). White furnace: 100 % within 0.01 %.
//
// Archetype 1 - CONDUCTOR (gold, copper, aluminum, silver, raw steel)
//   No diffuse part (free electrons absorb what enters). Surface reflection only: exact conductor Fresnel from the complex
//   index n + i k per color channel (tinted, high already at normal incidence), GGX microfacets, Kulla-Conty per channel.
//   Tables: E1, luminance of the total reflectance (data view), Cn = 1.
//
// Adding an archetype later: give it a LS_MAT_* number, write its Eval / Pdf / Sample, add a case in LS_EvalBase,
// LS_PdfBase and LS_SampleBase, and a C# material class (see MaterialDielectric_LIGHTING_SIMULATION_0.cs).
//
// Capabilities (switched on per material, off by default): the material's type number carries them.
//   bits 0-7 archetype (LS_Type), bits 8-15 capability flags (LS_CapFlags), bits 16-30 index into _LS_Caps.
//   A material with no capability pays one bit test. MaterialBase_LIGHTING_SIMULATION_0.cs fills the record.
//   Emission: a glowing surface (radiance x cos^m) or, on a transmissive body, a glow inside (per scene unit of path).
//   Clearcoat: a clear layer over a dielectric or conductor base. The coat is a dielectric record of its own (coatMat:
//     GGX + exact Fresnel + Kulla-Conty; table slot 2 = energy table for a white base, slots 3-5 = per color); the base
//     under the coat is a copy of the base with the coat's index as its outside (underMat). f = (1 - w) f_base +
//     w [f_coat + (1/n^2) (1 - Es(v)) (1 - Es(l)) C(v) C(l) T M f_under], T = tint along the path inside the coat.
//     C (per color) makes the model reflect at every angle what the real layered system does, light bouncing between
//     coat and base included (adding method, CoatModel_LIGHTING_SIMULATION_0 in C#); M = 1 then, MultiWhite in the furnace.
//   Pattern: a second material (patternMat) painted on in veins, rings, patches, speckles or cracks, fixed to the object.
//     LS_PatternMask gives its share m at a point; the renderer takes the second material with probability m at each hit.

#ifndef MATERIAL_LIGHTING_SIMULATION_0_INCLUDED
#define MATERIAL_LIGHTING_SIMULATION_0_INCLUDED

#define LS_PI      3.14159265f
#define LS_TWO_PI  6.28318531f
#define LS_INV_PI  0.31830989f

#define LS_MAT_DIELECTRIC 0
#define LS_MAT_CONDUCTOR  1
#define LS_MAT_TRANSMISSIVE 2

#define LS_LOBE_DIFFUSE  1
#define LS_LOBE_SPECULAR 2
#define LS_LOBE_ALL      3

#define LS_TABLE_SIZE    32      // MaterialMath_LIGHTING_SIMULATION_0.TableSize
#define LS_MIN_ROUGHNESS 0.02f   // GGX alpha = 0.0004: near-mirror, still a finite lobe

// One material. Must match MaterialBase_LIGHTING_SIMULATION_0.Gpu (128 bytes). Fields a type does not use are 0.
struct LSMaterial {
    int    type;              // LS_MAT_*
    float3 albedo;            // body albedo (linear), solved from the observed albedo on the C# side
    float  roughness;         // specular roughness 0..1 (alpha = roughness^2)
    float  ior;               // index of refraction (air = 1)
    float  diffuseRoughness;  // EON roughness 0..1, 0 = Lambert
    float  fresnelExact;      // 1 = exact Fresnel, 0 = Schlick
    float  msScale;           // Kulla-Conty multiple-scattering Fresnel (0 = off)
    float  e1Avg;             // hemispherical average of E1
    float  fInt;              // share of the body light the boundary sends back inside
    float  invEta2;           // 1 / n^2
    int    tableOffset;       // first float of this material in _LS_MaterialTables
    float3 eta;               // conductor: n per channel. Transmissive: index per color (R, G, B), all equal = no dispersion
    float3 extinction;        // conductor: k per channel
    float  waveAmp;           // transmissive: amplitude of each wave component (scene units), 0 = smooth surface
    float3 msColor;           // conductor: multiple-scattering Fresnel per channel
    float  waveK;             // transmissive: mean wave number of the ripples (radians per scene unit)
    float3 absorption;        // transmissive: absorption per scene unit (1 unit = 1 cm) per color = -ln(transmittance of 1 cm)
    float  waveSeed;          // transmissive: seed of the ripple pattern (a whole number)
    float3 scattering;        // transmissive: scattering per scene unit (1 unit = 1 cm) per color (milky glass, cloudy ice)
    float  hgG;               // transmissive: Henyey-Greenstein anisotropy, -1 back .. 0 even .. 1 forward
};

// Capability values of one material. Must match MaterialBase_LIGHTING_SIMULATION_0.CapsGpu (216 bytes).
#define LS_CAP_EMISSION 1
#define LS_CAP_COAT     2
#define LS_CAP_ANISO    4
#define LS_CAP_SHEEN    8
#define LS_CAP_FILM     16
#define LS_CAP_SSS      32
#define LS_CAP_PATTERN  64
#define LS_SLOT_ANISO_ES 20     // table slots 20 to 27: anisotropic non-metal reflectance
#define LS_SLOT_FILM     28     // table slots 28 to 33: thin film
#define LS_FILM_POINTS   64
#define LS_SLOT_SHEEN   14      // table slots 14 to 19: sheen
#define LS_SLOT_ANISO_E1 6      // table slots 6 to 13: energy table of an anisotropic metal
#define LS_ANISO_ROWS    8
struct LSCaps {
    float3 emit;              // emission: radiance straight out of the surface (color x strength); transmissive: glow per scene unit
    float  emitExponent;      // emission: beam exponent m (cos^m), 0 = even
    int    coatMat;           // clearcoat: index of the coat layer record in _LS_Materials
    int    underMat;          // clearcoat: index of the base-under-the-coat record
    float  coatWeight;        // clearcoat: share of the surface that has the coat
    float  coatIor;           // clearcoat: index of the coat (for the path length inside it)
    float3 coatTau;           // clearcoat: optical depth of one pass straight through the coat, per color = -ln(tint) / 2
    float  coatBaseLum;       // clearcoat: luminance of the base's average albedo (sampling choice)
    float3 coatMulti;         // clearcoat: 1 / (1 - base albedo x coat internal reflectance x tint^2), per color
    float  coatMultiWhite;    // clearcoat: the same with a white base and no tint (furnace test)
    float3 grainAxis;         // anisotropy: axis of the grain circles (mode 0), or the fixed grain direction (mode 2)
    float  anisoAspect;       // anisotropy: alpha along the grain x aspect, across it / aspect
    float  grainCos;          // anisotropy: cos and sin of the grain angle
    float  grainSin;
    int    grainMode;
    float  grainPad;
    float3 sheenColor;        // sheen: color of the fibers
    float  sheenAlpha;        // sheen: fiber roughness^2
    float  sheenWeight;       // sheen: share of the surface covered by fibers
    float  sheenBaseLum;      // sheen: brightness of the base (sampling choice)
    float  sheenPad0;
    float  sheenPad1;
    float  filmIor;           // thin film: index of the film
    float  filmSwirl;         // thin film: thickness variation
    float  filmTop;           // thin film: thickness at the top and bottom of the object (nm)
    float  filmBottom;
    float  filmDMax;          // thin film: largest thickness anywhere
    int    filmSeed;
    int    filmTable;         // thin film: first float of the material's table in _LS_FilmTables
    int    filmRows;
    int    sssBudget;         // subsurface: most scattering steps inside, per path
    int    filmMode;          // thin film on Transmissive: 0 coating on the body, 1 shell (soap bubble)
    int    filmKind;          // thin film: 0 one film, 1 stack of layers (the thickness axis is the stack scale x 100)
    int    patternMat;        // pattern: index of the second material in _LS_Materials
    int    patternType;       // pattern: LS_PAT_*
    float  patternFreq;       // pattern: cells per scene unit (10 / size in mm)
    float  patternTurb;       // pattern: turbulence (veins, rings, patches) or cell jitter 0 to 1 (speckles, cracks)
    float  patternEdge0;      // pattern: the soft step from edge0 to edge1 of the pattern value (solved for the coverage)
    float  patternEdge1;
    float  patternCover;      // pattern: speckles, share of the grains that are the second material
    float3 patternAxis;       // pattern: veins, across them; rings, their axis (object space, unit length)
    int    patternSeed;       // pattern: hash of the seed
};

// Where the surface point is, from its object's center: the film thickness depends on it. Set by the renderer.
static float3 LS_FilmPoint = float3(0.0f, 0.0f, 0.0f);

StructuredBuffer<LSMaterial> _LS_Materials;
StructuredBuffer<float>      _LS_MaterialTables;
StructuredBuffer<LSCaps>     _LS_Caps;

int    LS_Type(LSMaterial m)     { return m.type & 0xFF; }
int    LS_CapFlags(LSMaterial m) { return (m.type >> 8) & 0xFF; }
LSCaps LS_GetCaps(LSMaterial m)  { return _LS_Caps[m.type >> 16]; }

// ------------------------------------------------------------------ helpers
float LS_Luminance(float3 c) { return dot(c, float3(0.2126f, 0.7152f, 0.0722f)); }

// Orthonormal frame around a unit normal n (Duff et al. 2017, branchless)
void LS_BuildFrame(float3 n, out float3 t, out float3 b) {
    float s = n.z >= 0.0f ? 1.0f : -1.0f;
    float a = -1.0f / (s + n.z);
    float k = n.x * n.y * a;
    t = float3(1.0f + s * n.x * n.x * a, s * k, -s * n.x);
    b = float3(k, s + n.y * n.y * a, -n.y);
}
float3 LS_ToLocal(float3 w, float3 t, float3 b, float3 n) { return float3(dot(w, t), dot(w, b), dot(w, n)); }
float3 LS_ToWorld(float3 w, float3 t, float3 b, float3 n) { return w.x * t + w.y * b + w.z * n; }

// Linear lookup in a table of LS_TABLE_SIZE entries at cos(angle) = k / (LS_TABLE_SIZE - 1)
float LS_Table(int offset, float mu) {
    float x = saturate(mu) * (LS_TABLE_SIZE - 1);
    int i = min((int)x, LS_TABLE_SIZE - 2);
    float f = x - (float)i;
    return lerp(_LS_MaterialTables[offset + i], _LS_MaterialTables[offset + i + 1], f);
}
float LS_E1(LSMaterial m, float mu) { return LS_Table(m.tableOffset, mu); }                   // GGX albedo, F = 1
float LS_Es(LSMaterial m, float mu) { return LS_Table(m.tableOffset + LS_TABLE_SIZE, mu); }   // full specular albedo
float LS_Cn(LSMaterial m, float mu) { return LS_Table(m.tableOffset + 2 * LS_TABLE_SIZE, mu); }   // diffuse energy normalization

// ------------------------------------------------------------------ Fresnel
float LS_F0FromIor(float n) { float r = (n - 1.0f) / (n + 1.0f); return r * r; }

// Exact unpolarized Fresnel reflectance, light in air (index 1) arriving on a medium of index n. cosI = cos(angle to the normal).
float LS_FresnelExact(float cosI, float n) {
    cosI = saturate(cosI);
    float sinT2 = (1.0f - cosI * cosI) / (n * n);
    if (sinT2 >= 1.0f) return 1.0f;
    float cosT = sqrt(1.0f - sinT2);
    float rs = (cosI - n * cosT) / (cosI + n * cosT);
    float rp = (n * cosI - cosT) / (n * cosI + cosT);
    return 0.5f * (rs * rs + rp * rp);
}

// Schlick approximation: F0 + (1 - F0)(1 - cos)^5
float LS_FresnelSchlick(float cosI, float f0) {
    float m = 1.0f - saturate(cosI);
    float m2 = m * m;
    return f0 + (1.0f - f0) * m2 * m2 * m;
}

float LS_Fresnel(float cosI, float n, bool exact) {
    return exact ? LS_FresnelExact(cosI, n) : LS_FresnelSchlick(cosI, LS_F0FromIor(n));
}

// Exact unpolarized Fresnel reflectance of a conductor (complex index n + i k per channel), light from air
float3 LS_FresnelConductor(float cosI, float3 n, float3 k) {
    cosI = saturate(cosI);
    float c2 = cosI * cosI, s2 = 1.0f - c2;
    float3 n2 = n * n, k2 = k * k;
    float3 t0 = n2 - k2 - s2;
    float3 a2b2 = sqrt(t0 * t0 + 4.0f * n2 * k2);
    float3 a = sqrt(max(0.5f * (a2b2 + t0), 0.0f));
    float3 t1 = a2b2 + c2, t2 = 2.0f * a * cosI;
    float3 rs = (t1 - t2) / (t1 + t2);
    float3 t3 = c2 * a2b2 + s2 * s2, t4 = t2 * s2;
    float3 rp = rs * (t3 - t4) / (t3 + t4);
    return 0.5f * (rs + rp);
}

// ------------------------------------------------------------------ GGX microfacet
float LS_Alpha(float roughness) { float r = clamp(roughness, LS_MIN_ROUGHNESS, 1.0f); return r * r; }

float LS_GGX_D(float NoH, float a2) {
    float d = NoH * NoH * (a2 - 1.0f) + 1.0f;
    return a2 / (LS_PI * d * d);
}

float LS_GGX_Lambda(float NoX, float a2) {
    float c2 = max(NoX * NoX, 1e-7f);
    float tan2 = (1.0f - c2) / c2;
    return 0.5f * (-1.0f + sqrt(1.0f + a2 * tan2));
}

// Visible-normal sampling (Heitz 2018, "Sampling the GGX Distribution of Visible Normals"). v in the local frame.
float3 LS_SampleGGXVNDF(float3 v, float alpha, float u1, float u2) {
    float3 vh = normalize(float3(alpha * v.x, alpha * v.y, v.z));
    float lensq = vh.x * vh.x + vh.y * vh.y;
    float3 T1 = lensq > 0.0f ? float3(-vh.y, vh.x, 0.0f) * rsqrt(lensq) : float3(1.0f, 0.0f, 0.0f);
    float3 T2 = cross(vh, T1);
    float r = sqrt(u1);
    float phi = LS_TWO_PI * u2;
    float t1 = r * cos(phi);
    float t2 = r * sin(phi);
    float s = 0.5f * (1.0f + vh.z);
    t2 = (1.0f - s) * sqrt(max(1.0f - t1 * t1, 0.0f)) + s * t2;
    float3 nh = t1 * T1 + t2 * T2 + sqrt(max(1.0f - t1 * t1 - t2 * t2, 0.0f)) * vh;
    return normalize(float3(alpha * nh.x, alpha * nh.y, max(nh.z, 1e-6f)));
}

// ------------------------------------------------------------------ anisotropic GGX (a.x along local x = the grain, a.y across)
bool LS_IsAniso(LSMaterial m) { return (LS_CapFlags(m) & LS_CAP_ANISO) != 0; }

// Roughness along the grain (x) and across it (y). Their product is alpha^2, as for the round highlight.
float2 LS_AlphaXY(LSMaterial m) {
    float a = LS_Alpha(m.roughness);
    float s = 1.0f;                                  // no grain: round highlight
    if (LS_IsAniso(m)) s = LS_GetCaps(m).anisoAspect;
    return max(float2(a * s, a / s), LS_MIN_ROUGHNESS * LS_MIN_ROUGHNESS);
}

float LS_GGX_D2(float3 h, float2 a) {          // how many microfacets face h
    float3 s = float3(h.x / a.x, h.y / a.y, h.z);
    float d = dot(s, s);
    return 1.0f / (LS_PI * a.x * a.y * d * d);
}

float LS_GGX_Lambda2(float3 w, float2 a) {     // shadowing of direction w by the grooves
    float t = (a.x * a.x * w.x * w.x + a.y * a.y * w.y * w.y) / max(w.z * w.z, 1e-7f);
    return 0.5f * (-1.0f + sqrt(1.0f + t));
}

// Visible-normal sampling with two roughness values (Heitz 2018: stretch, sample, unstretch)
float3 LS_SampleGGXVNDF2(float3 v, float2 a, float u1, float u2) {
    float3 vh = normalize(float3(a.x * v.x, a.y * v.y, v.z));
    float lensq = vh.x * vh.x + vh.y * vh.y;
    float3 T1 = float3(1.0f, 0.0f, 0.0f);
    if (lensq > 0.0f) T1 = float3(-vh.y, vh.x, 0.0f) * rsqrt(lensq);
    float3 T2 = cross(vh, T1);
    float r = sqrt(u1);
    float phi = LS_TWO_PI * u2;
    float t1 = r * cos(phi);
    float t2 = r * sin(phi);
    float s = 0.5f * (1.0f + vh.z);
    t2 = (1.0f - s) * sqrt(max(1.0f - t1 * t1, 0.0f)) + s * t2;
    float3 nh = t1 * T1 + t2 * T2 + sqrt(max(1.0f - t1 * t1 - t2 * t2, 0.0f)) * vh;
    return normalize(float3(a.x * nh.x, a.y * nh.y, max(nh.z, 1e-6f)));
}

// Energy table E1 toward direction w: row = azimuth of w from the grain (0 to 90 deg), entry = cos(angle). Bilinear.
float LS_Table2D(LSMaterial m, int slot, float3 w) {
    float x = saturate(w.z) * (LS_TABLE_SIZE - 1);
    int i = min((int)x, LS_TABLE_SIZE - 2);
    float y = 0.0f;
    if (w.x * w.x + w.y * w.y > 1e-12f) y = atan2(abs(w.y), abs(w.x)) * (2.0f / LS_PI) * (LS_ANISO_ROWS - 1);
    int j = min((int)y, LS_ANISO_ROWS - 2);
    int o = m.tableOffset + (slot + j) * LS_TABLE_SIZE + i;
    float fx = x - (float)i;
    return lerp(lerp(_LS_MaterialTables[o], _LS_MaterialTables[o + 1], fx),
                lerp(_LS_MaterialTables[o + LS_TABLE_SIZE], _LS_MaterialTables[o + LS_TABLE_SIZE + 1], fx), y - (float)j);
}

float LS_E1Aniso(LSMaterial m, float3 w) { return LS_Table2D(m, LS_SLOT_ANISO_E1, w); }

// E1 and Es toward direction w: the 2D tables with a grain, otherwise the 1D tables
float LS_E1At(LSMaterial m, float3 w, bool aniso) {
    float e;
    [branch]
    if (aniso) e = LS_Table2D(m, LS_SLOT_ANISO_E1, w);
    else       e = LS_Table(m.tableOffset, w.z);
    return e;
}
float LS_EsAt(LSMaterial m, float3 w, bool aniso) {
    float e;
    [branch]
    if (aniso) e = LS_Table2D(m, LS_SLOT_ANISO_ES, w);
    else       e = LS_Table(m.tableOffset + LS_TABLE_SIZE, w.z);
    return e;
}

// Shading frame at a surface point: x = the grain on an anisotropic material, any frame otherwise. n = unit normal facing
// the viewer, pc = the point from the object's center. Grain: circles around an axis through the center (lathe-turned), or
// a fixed direction laid on the surface, then turned by the grain angle. On the axis itself (the two poles) any frame.
void LS_ShadingFrame(LSMaterial m, float3 n, float3 pc, out float3 t, out float3 b) {
    LS_BuildFrame(n, t, b);
    [branch]
    if (LS_IsAniso(m)) {
        LSCaps c = LS_GetCaps(m);
        float3 g = cross(c.grainAxis, pc);
        if (c.grainMode == 2) g = c.grainAxis;
        g -= dot(g, n) * n;
        float gl = dot(g, g);
        if (gl > 1e-12f) {
            g *= rsqrt(gl);
            t = c.grainCos * g + c.grainSin * cross(n, g);
            b = cross(n, t);
        }
    }
}

// ------------------------------------------------------------------ EON rough diffuse (albedo 1)
// Portsmouth, Kutz, Hill 2024, "EON: A practical energy-preserving rough diffuse BRDF" (used by OpenPBR).
// r = diffuse roughness 0..1, 0 = Lambert. With albedo 1 its directional albedo is 1 at every angle.
#define LS_FON_C1 (0.5f - 2.0f / (3.0f * LS_PI))
#define LS_FON_C2 (2.0f / 3.0f - 28.0f / (15.0f * LS_PI))

float LS_FonAlbedo(float mu, float r) {   // closed-form directional albedo of the single-scattering part
    mu = max(mu, 1e-6f);
    float AF = 1.0f / (1.0f + LS_FON_C1 * r);
    float Si = sqrt(saturate(1.0f - mu * mu));
    float G = Si * (acos(saturate(mu)) - Si * mu) + (2.0f / 3.0f) * ((Si / mu) * (1.0f - Si * Si * Si) - Si);
    return AF + (r * AF * LS_INV_PI) * G;
}

float LS_EonWhite(float3 v, float3 l, float r) {
    if (r <= 0.0f) return LS_INV_PI;
    float s = dot(l, v) - l.z * v.z;
    float sOverT = s > 0.0f ? s / max(l.z, v.z) : s;
    float AF = 1.0f / (1.0f + LS_FON_C1 * r);
    float fss = AF * (1.0f + r * sOverT) * LS_INV_PI;
    float avgEF = AF * (1.0f + LS_FON_C2 * r);
    const float eps = 1e-7f;
    float fms = max(eps, 1.0f - LS_FonAlbedo(v.z, r)) * max(eps, 1.0f - LS_FonAlbedo(l.z, r)) / (LS_PI * max(eps, 1.0f - avgEF));
    return fss + fms;
}

// ------------------------------------------------------------------ sheen fibers (Charlie distribution)
// Estevez & Kulla 2017, "Production Friendly Microfacet Sheen BRDF": D = (2 + 1/alpha) sin^(1/alpha)(theta_h) / (2 pi), the
// fitted shadowing Lambda below (the form published with glTF KHR_materials_sheen), V = 1 / ((1 + L(v) + L(l)) 4 v.z l.z)
// at most 1. alpha = roughness^2. Twin: SheenMath_LIGHTING_SIMULATION_0.
float LS_CharlieD(float noh, float alpha) {
    float inv = 1.0f / alpha;
    float s2 = max(1.0f - noh * noh, 0.0f);
    return (2.0f + inv) * pow(s2, 0.5f * inv) / LS_TWO_PI;
}

float LS_CharlieL(float x, float alpha) {
    float t = (1.0f - alpha) * (1.0f - alpha);
    float a = lerp(21.5473f, 25.3245f, t);
    float b = lerp(3.82987f, 3.32435f, t);
    float c = lerp(0.19823f, 0.16801f, t);
    float d = lerp(-1.97760f, -1.27393f, t);
    float e = lerp(-4.32054f, -4.85967f, t);
    float xc = x > 0.0f ? pow(x, c) : 0.0f;
    return a / (1.0f + b * xc) + d * x + e;
}

float LS_CharlieLambda(float mu, float alpha) {
    return mu < 0.5f ? exp(LS_CharlieL(mu, alpha)) : exp(2.0f * LS_CharlieL(0.5f, alpha) - LS_CharlieL(1.0f - mu, alpha));
}

// The fiber layer's BRDF with white fibers, without the cosine
float LS_SheenBRDF(float3 v, float3 l, float alpha) {
    float3 h = normalize(v + l);
    float V = 1.0f / ((1.0f + LS_CharlieLambda(v.z, alpha) + LS_CharlieLambda(l.z, alpha)) * 4.0f * v.z * l.z);
    return LS_CharlieD(h.z, alpha) * min(V, 1.0f);
}

// Sampling the fiber lobe: half the time the exact Charlie distribution of fiber normals (sin(theta_h) = u^(alpha / (1 + 2 alpha)),
// reflected), half the time uniform over the hemisphere. pdf = the mixture.
float LS_SheenLobePdf(float3 v, float3 l, float alpha) {
    float3 h = normalize(v + l);
    float voh = dot(v, h);
    float pd = voh > 0.0f ? LS_CharlieD(h.z, alpha) * h.z / (4.0f * voh) : 0.0f;
    return 0.5f * pd + 0.5f / LS_TWO_PI;
}

bool LS_SheenLobeSample(float3 v, float alpha, float3 u, out float3 l) {
    bool ok;
    if (u.x < 0.5f) {
        float st = pow(max(u.y, 1e-12f), alpha / (1.0f + 2.0f * alpha));
        float ct = sqrt(max(1.0f - st * st, 0.0f));
        float ph = LS_TWO_PI * u.z;
        float3 h = float3(st * cos(ph), st * sin(ph), ct);
        float voh = dot(v, h);
        l = 2.0f * voh * h - v;
        ok = voh > 0.0f && l.z > 0.0f;
    } else {
        float z = u.y, r = sqrt(max(1.0f - z * z, 0.0f)), ph = LS_TWO_PI * u.z;
        l = float3(r * cos(ph), r * sin(ph), z);
        ok = z > 0.0f;
    }
    return ok;
}

// ------------------------------------------------------------------ thin film (soap bubble, oil slick)
// The film's reflectance per color comes from the material's own table, computed once in C#
// (ThinFilm_LIGHTING_SIMULATION_0.Table): the exact Airy sum of every reflection inside the film (s and p polarization), over
// 72 bands of 5 nm from 380 to 740 nm, each averaged exactly, weighted into red, green and blue with the CIE 1931 color
// matching functions (fit of Wyman, Sloan & Shirley 2013) in linear sRGB; colors outside sRGB clipped to 0..1. Its axes:
// the cosine c0 of the light in air (column sqrt(c0), dense toward grazing) and the optical thickness d x cos(angle inside the
// film), from 0 to filmDMax; in these coordinates the fringes keep one period at every angle. Twin: ThinFilm.Lookup.
#define LS_FILM_COS 64
StructuredBuffer<float> _LS_FilmTables;

float3 LS_FilmTexel(int o) { return float3(_LS_FilmTables[o], _LS_FilmTables[o + 1], _LS_FilmTables[o + 2]); }

float3 LS_FilmReflectance(LSCaps c, float c0, float d) {
    c0 = saturate(c0);
    float cf = 1.0f;   // a stack has no single film angle: its table axis is the stack scale
    if (c.filmKind == 0) cf = sqrt(max(1.0f - (1.0f - c0 * c0) / (c.filmIor * c.filmIor), 0.0f));
    float x = sqrt(c0) * (LS_FILM_COS - 1);
    float y = saturate(d * cf / max(c.filmDMax, 1e-3f)) * (c.filmRows - 1);
    int i = min((int)x, LS_FILM_COS - 2);
    int j = min((int)y, c.filmRows - 2);
    float fx = x - (float)i, fy = y - (float)j;
    int o = c.filmTable + (j * LS_FILM_COS + i) * 3;
    int o2 = o + LS_FILM_COS * 3;
    return lerp(lerp(LS_FilmTexel(o), LS_FilmTexel(o + 3), fx), lerp(LS_FilmTexel(o2), LS_FilmTexel(o2 + 3), fx), fy);
}

bool LS_HasFilm(LSMaterial m) { return (LS_CapFlags(m) & LS_CAP_FILM) != 0; }

// Specular albedo of a film-coated dielectric boundary per color toward cosine mu: the table's single scattering scaled by
// the film's reflectance over the bare surface's at that angle, plus the light bouncing between microfacets (unchanged).
// Exact for a smooth surface; on a rough one the scaling at the surface's own angle is an approximation (checked by K6).
float3 LS_FilmEs(LSMaterial m, LSCaps c, float mu, float d) {
    float ms = m.msScale * (1.0f - LS_Table(m.tableOffset, mu));
    float ss = LS_Table(m.tableOffset + LS_TABLE_SIZE, mu) - ms;
    float F = LS_Fresnel(mu, m.ior, m.fresnelExact > 0.5f);
    float3 R = LS_FilmReflectance(c, mu, d);
    return ss * R / max(F, 1e-6f) + ms;
}

// Share of the body light the film-coated boundary sends back inside, per color: 1 - (1 - average of LS_FilmEs) / n^2,
// the average read from the material's table over the thickness (slots 28-33, 64 points from 0 to filmDMax)
float3 LS_FilmFInt(LSMaterial m, LSCaps c, float d) {
    float x = saturate(d / max(c.filmDMax, 1e-3f)) * (LS_FILM_POINTS - 1);
    int i = min((int)x, LS_FILM_POINTS - 2);
    float f = x - (float)i;
    int o = m.tableOffset + LS_SLOT_FILM * LS_TABLE_SIZE + i;
    float3 avg = float3(lerp(_LS_MaterialTables[o], _LS_MaterialTables[o + 1], f),
                        lerp(_LS_MaterialTables[o + LS_FILM_POINTS], _LS_MaterialTables[o + LS_FILM_POINTS + 1], f),
                        lerp(_LS_MaterialTables[o + 2 * LS_FILM_POINTS], _LS_MaterialTables[o + 2 * LS_FILM_POINTS + 1], f));
    return 1.0f - (1.0f - avg) * m.invEta2;
}

// ------------------------------------------------------------------ archetype 0: dielectric
// white = true: body albedo 1 (white furnace test)
float3 LS_EvalDielectric(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    if (v.z <= 0.0f || l.z <= 0.0f) return float3(0.0f, 0.0f, 0.0f);
    float3 f = float3(0.0f, 0.0f, 0.0f);
    if (lobes & LS_LOBE_SPECULAR) {
        float a2 = LS_Alpha(m.roughness); a2 *= a2;
        float3 h = normalize(v + l);
        float F = LS_Fresnel(dot(v, h), m.ior, m.fresnelExact > 0.5f);
        float D = LS_GGX_D(h.z, a2);
        float G = 1.0f / (1.0f + LS_GGX_Lambda(v.z, a2) + LS_GGX_Lambda(l.z, a2));
        float spec = F * D * G / (4.0f * v.z * l.z);
        if (m.msScale > 0.0f)   // Kulla-Conty: light that bounced between microfacets
            spec += m.msScale * (1.0f - LS_E1(m, v.z)) * (1.0f - LS_E1(m, l.z)) / (LS_PI * max(1.0f - m.e1Avg, 1e-6f));
        f += spec;
    }
    if (lobes & LS_LOBE_DIFFUSE) {
        float3 rho = white ? float3(1.0f, 1.0f, 1.0f) : m.albedo;
        float3 multi = rho / max(1.0f - rho * m.fInt, 1e-6f);   // scatters again after internal reflections
        f += multi * (m.invEta2 * (1.0f - LS_Es(m, v.z)) * (1.0f - LS_Es(m, l.z)) * LS_Cn(m, v.z) * LS_Cn(m, l.z)
                      * LS_EonWhite(v, l, m.diffuseRoughness));
    }
    return f;
}

// Chance of picking the specular sampling branch (the rest is cosine-weighted, which also covers the multiple-scattering term)
float LS_SpecularChance(LSMaterial m, float3 v, int lobes, bool white) {
    if ((lobes & LS_LOBE_DIFFUSE) == 0) return 1.0f;
    if ((lobes & LS_LOBE_SPECULAR) == 0) return 0.0f;
    float es = LS_Es(m, v.z);
    float d = (1.0f - es) * (white ? 1.0f : LS_Luminance(m.albedo));
    return clamp(es / max(es + d, 1e-6f), 0.25f, 0.9f);
}

float LS_PdfDielectric(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    if (v.z <= 0.0f || l.z <= 0.0f) return 0.0f;
    float pSpec = LS_SpecularChance(m, v, lobes, white);
    float pdf = 0.0f;
    if (pSpec > 0.0f) {
        float a2 = LS_Alpha(m.roughness); a2 *= a2;
        float3 h = normalize(v + l);
        float G1 = 1.0f / (1.0f + LS_GGX_Lambda(v.z, a2));
        pdf += pSpec * G1 * LS_GGX_D(h.z, a2) / (4.0f * v.z);   // visible-normal pdf of the reflected direction
    }
    if (pSpec < 1.0f) pdf += (1.0f - pSpec) * l.z * LS_INV_PI;  // cosine-weighted
    return pdf;
}

bool LS_SampleDielectric(LSMaterial m, float3 v, float3 u, int lobes, bool white, out float3 l) {
    l = float3(0.0f, 0.0f, 1.0f);
    if (v.z <= 0.0f) return false;
    if (u.x < LS_SpecularChance(m, v, lobes, white)) {
        float3 h = LS_SampleGGXVNDF(v, LS_Alpha(m.roughness), u.y, u.z);
        l = 2.0f * dot(v, h) * h - v;
    } else {
        float r = sqrt(u.y);
        float phi = LS_TWO_PI * u.z;
        l = float3(r * cos(phi), r * sin(phi), sqrt(max(1.0f - u.y, 0.0f)));
    }
    return l.z > 0.0f;
}

// ------------------------------------------------------------------ archetype 1: conductor (metal)
// No diffuse part: everything is surface reflection with the per-channel conductor Fresnel, plus the per-channel
// Kulla-Conty term. white = true: F = 1 (white furnace test: roughness alone must lose no light).
float3 LS_EvalConductor(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    if (v.z <= 0.0f || l.z <= 0.0f || (lobes & LS_LOBE_SPECULAR) == 0) return float3(0.0f, 0.0f, 0.0f);
    float a2 = LS_Alpha(m.roughness); a2 *= a2;
    float3 h = normalize(v + l);
    float3 F = white ? float3(1.0f, 1.0f, 1.0f) : LS_FresnelConductor(dot(v, h), m.eta, m.extinction);
    float D = LS_GGX_D(h.z, a2);
    float G = 1.0f / (1.0f + LS_GGX_Lambda(v.z, a2) + LS_GGX_Lambda(l.z, a2));
    float3 f = F * (D * G / (4.0f * v.z * l.z));
    if (max(m.msColor.r, max(m.msColor.g, m.msColor.b)) > 0.0f) {
        float3 ms = white ? float3(1.0f, 1.0f, 1.0f) : m.msColor;
        f += ms * ((1.0f - LS_E1(m, v.z)) * (1.0f - LS_E1(m, l.z)) / (LS_PI * max(1.0f - m.e1Avg, 1e-6f)));
    }
    return f;
}

// Mostly visible-normal sampling; 10 % cosine sampling covers the broad multiple-scattering term
float LS_ConductorSpecularChance(LSMaterial m) { return max(m.msColor.r, max(m.msColor.g, m.msColor.b)) > 0.0f ? 0.9f : 1.0f; }

float LS_PdfConductor(LSMaterial m, float3 v, float3 l) {
    if (v.z <= 0.0f || l.z <= 0.0f) return 0.0f;
    float pSpec = LS_ConductorSpecularChance(m);
    float a2 = LS_Alpha(m.roughness); a2 *= a2;
    float3 h = normalize(v + l);
    float G1 = 1.0f / (1.0f + LS_GGX_Lambda(v.z, a2));
    return pSpec * G1 * LS_GGX_D(h.z, a2) / (4.0f * v.z) + (1.0f - pSpec) * l.z * LS_INV_PI;
}

bool LS_SampleConductor(LSMaterial m, float3 v, float3 u, out float3 l) {
    l = float3(0.0f, 0.0f, 1.0f);
    if (v.z <= 0.0f) return false;
    if (u.x < LS_ConductorSpecularChance(m)) {
        float3 h = LS_SampleGGXVNDF(v, LS_Alpha(m.roughness), u.y, u.z);
        l = 2.0f * dot(v, h) * h - v;
    } else {
        float r = sqrt(u.y);
        float phi = LS_TWO_PI * u.z;
        l = float3(r * cos(phi), r * sin(phi), sqrt(max(1.0f - u.y, 0.0f)));
    }
    return l.z > 0.0f;
}

// Metal with a grain: the same model with two roughness values and the 2D energy table (local x = the grain)
float3 LS_EvalConductorX(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    float3 f = float3(0.0f, 0.0f, 0.0f);
    if (v.z > 0.0f && l.z > 0.0f && (lobes & LS_LOBE_SPECULAR) != 0) {
        float2 a = LS_AlphaXY(m);
        float3 h = normalize(v + l);
        float3 F = float3(1.0f, 1.0f, 1.0f);
        if (!white) F = LS_FresnelConductor(dot(v, h), m.eta, m.extinction);
        float G = 1.0f / (1.0f + LS_GGX_Lambda2(v, a) + LS_GGX_Lambda2(l, a));
        f = F * (LS_GGX_D2(h, a) * G / (4.0f * v.z * l.z));
        if (max(m.msColor.r, max(m.msColor.g, m.msColor.b)) > 0.0f) {
            float3 ms = m.msColor;
            if (white) ms = float3(1.0f, 1.0f, 1.0f);
            f += ms * ((1.0f - LS_E1Aniso(m, v)) * (1.0f - LS_E1Aniso(m, l)) / (LS_PI * max(1.0f - m.e1Avg, 1e-6f)));
        }
    }
    return f;
}

float LS_PdfConductorX(LSMaterial m, float3 v, float3 l) {
    float pdf = 0.0f;
    if (v.z > 0.0f && l.z > 0.0f) {
        float pSpec = LS_ConductorSpecularChance(m);
        float2 a = LS_AlphaXY(m);
        float3 h = normalize(v + l);
        pdf = pSpec * LS_GGX_D2(h, a) / ((1.0f + LS_GGX_Lambda2(v, a)) * 4.0f * v.z) + (1.0f - pSpec) * l.z * LS_INV_PI;
    }
    return pdf;
}

bool LS_SampleConductorX(LSMaterial m, float3 v, float3 u, out float3 l) {
    l = float3(0.0f, 0.0f, 1.0f);
    bool ok = false;
    if (v.z > 0.0f) {
        if (u.x < LS_ConductorSpecularChance(m)) {
            float3 h = LS_SampleGGXVNDF2(v, LS_AlphaXY(m), u.y, u.z);
            l = 2.0f * dot(v, h) * h - v;
        } else {
            float r = sqrt(u.y);
            float phi = LS_TWO_PI * u.z;
            l = float3(r * cos(phi), r * sin(phi), sqrt(max(1.0f - u.y, 0.0f)));
        }
        ok = l.z > 0.0f;
    }
    return ok;
}

// ------------------------------------------------------------------ archetype 2: transmissive (glass, water, ice)
// Smooth boundary, so reflection and refraction each go in one single direction (delta lobes): no light sampling.
// At every crossing one random choice, with the exact Fresnel probability, between reflection and refraction (Snell's
// law); inside, total internal reflection beyond the critical angle. The path loop attenuates the light inside the body
// by exp(-absorption x distance). Dispersion (gems): one index per color in eta; the path loop then follows one color
// per path from the first dispersive surface on (LS_IsDispersive). Ripples: LS_WaveNormal tilts the surface normal.
bool LS_IsDelta(LSMaterial m) { return LS_Type(m) == LS_MAT_TRANSMISSIVE; }
bool LS_IsDispersive(LSMaterial m) { return m.eta.x != m.eta.y || m.eta.y != m.eta.z; }

// rd = incoming direction. n = unit normal on the side the ray arrives from. front = the ray arrives from outside.
// newDir = the chosen direction, refracted = it goes through the surface.
// weight = radiance factor of the event: 1 for reflection, (n_in / n_out)^2 for refraction (radiance divided by n^2
// is what stays constant along a ray; the C# reference in the validation applies the same rule).
void LS_SampleTransmissive(LSMaterial m, float3 rd, float3 n, bool front, float u,
                           out float3 newDir, out bool refracted, out float weight) {
    float cosI = saturate(dot(-rd, n));
    float nRel = front ? m.ior : 1.0f / m.ior;      // n_out / n_in
    float F = LS_FresnelExact(cosI, nRel);          // 1 under total internal reflection
    newDir = reflect(rd, n);
    refracted = false;
    weight = 1.0f;
    if (u >= F) {
        float eta = front ? 1.0f / m.ior : m.ior;   // n_in / n_out
        float3 t = refract(rd, n, eta);
        if (dot(t, t) > 1e-10f) {
            newDir = normalize(t);
            refracted = true;
            weight = front ? 1.0f / (m.ior * m.ior) : m.ior * m.ior;
        }
    }
}

// One crossing of an interface between index n1 (side the ray comes from) and n2, smooth or rough.
// Rough (frosted): a microfacet normal is drawn from the GGX visible normals (Heitz 2018), then the exact Fresnel
// probability picks reflection or refraction about it (Walter et al. 2007). With visible-normal sampling and Fresnel chosen
// at random, the weight of either choice is G1 of the outgoing direction. A direction that ends on the wrong side of the
// geometric surface is dropped (weight 0): single-scattering microfacets lose that light, a known few % at high roughness.
// u.x = Fresnel choice, u.yz = microfacet. weight includes the radiance factor (n1 / n2)^2 on refraction.
void LS_SampleInterface(float3 rd, float3 n, float n1, float n2, float roughness, float3 u,
                        out float3 newDir, out bool refracted, out float weight) {
    float3 mN = n;
    float alpha = 0.0f;
    if (roughness > 0.0f) {
        float3 t, b;
        LS_BuildFrame(n, t, b);
        float3 v = LS_ToLocal(-rd, t, b, n);
        alpha = LS_Alpha(roughness);
        mN = normalize(LS_ToWorld(LS_SampleGGXVNDF(v, alpha, u.y, u.z), t, b, n));
    }
    newDir = reflect(rd, mN);
    refracted = false;
    weight = 1.0f;
    float cosI = dot(-rd, mN);
    if (cosI <= 0.0f) { weight = 0.0f; return; }
    float F = LS_FresnelExact(cosI, n2 / n1);     // 1 under total internal reflection
    if (u.x >= F) {
        float3 tr = refract(rd, mN, n1 / n2);
        if (dot(tr, tr) > 1e-10f) {
            newDir = normalize(tr);
            refracted = true;
            weight = (n1 / n2) * (n1 / n2);
        }
    }
    float on = dot(newDir, n);
    if (refracted ? on >= 0.0f : on <= 0.0f) { weight = 0.0f; return; }
    if (alpha > 0.0f) weight /= 1.0f + LS_GGX_Lambda(abs(on), alpha * alpha);
}

// Thin air crack inside a body (two faces, no interference): reflectance of the sheet from the one-face Fresnel R,
// all internal reflections summed (slab with no absorption): 2R / (1 + R). Beyond the critical angle R = 1, so 1.
float LS_SheetReflectance(float cosI, float nBody) {
    float R = LS_FresnelExact(cosI, 1.0f / nBody);
    return 2.0f * R / (1.0f + R);
}

// Henyey-Greenstein: new direction around the travel direction d. The pdf equals the phase function, so the weight is 1.
float3 LS_SampleHG(float3 d, float g, float2 u) {
    float c;
    if (abs(g) < 1e-3f) c = 1.0f - 2.0f * u.x;
    else {
        float s = (1.0f - g * g) / (1.0f - g + 2.0f * g * u.x);
        c = (1.0f + g * g - s * s) / (2.0f * g);
    }
    c = clamp(c, -1.0f, 1.0f);
    float sn = sqrt(max(0.0f, 1.0f - c * c));
    float ph = 2.0f * LS_PI * u.y;
    float3 t, b;
    LS_BuildFrame(d, t, b);
    return normalize(sn * cos(ph) * t + sn * sin(ph) * b + c * d);
}

// Wave surface (rippled water). Height field h(p) = sum of LS_WAVES components a sin(k (dir . p) + phase), p measured
// from the object's center. Each component's direction, wave number (0.6 to 1.4 x the mean) and phase come from an
// integer hash of the seed: MaterialMath_LIGHTING_SIMULATION_0.WaveComponent builds the same surface in C#.
// The surface itself stays a sphere (bump mapping): only the normal is tilted, by the height field's slope along the surface.
#define LS_WAVES 8
uint LS_Hash(uint v) {   // PCG hash, same as MaterialMath.PcgHash
    uint s = v * 747796405u + 2891336453u;
    uint w = ((s >> ((s >> 28u) + 4u)) ^ s) * 277803737u;
    return (w >> 22u) ^ w;
}
float LS_HashU(uint v) { return (float)(LS_Hash(v) >> 8) * (1.0f / 16777216.0f); }

void LS_WaveComponent(uint seed, int i, float kMean, out float3 dir, out float k, out float phase) {
    uint b = LS_Hash(seed) + (uint)i * 4u;
    float y = 1.0f - 2.0f * LS_HashU(b);
    float r = sqrt(max(0.0f, 1.0f - y * y));
    float ph = LS_TWO_PI * LS_HashU(b + 1u);
    dir = float3(r * cos(ph), y, r * sin(ph));
    k = kMean * (0.6f + 0.8f * LS_HashU(b + 2u));
    phase = LS_TWO_PI * LS_HashU(b + 3u);
}

// n = unit normal on the side the ray arrives from, p = hit point from the object's center, side = +1 when n is the
// outward normal (the ray arrives from outside), -1 when it is the inward one.
float3 LS_WaveNormal(float3 n, float3 p, float side, float amp, float kMean, uint seed) {
    float3 grad = float3(0.0f, 0.0f, 0.0f);
    [unroll]
    for (int i = 0; i < LS_WAVES; i++) {
        float3 dir; float k, phase;
        LS_WaveComponent(seed, i, kMean, dir, k, phase);
        grad += (amp * k * cos(k * dot(dir, p) + phase)) * dir;
    }
    float3 gt = grad - dot(grad, n) * n;   // slope along the surface
    return normalize(n - side * gt);
}

// Film thickness at a point (pc = from the object's center): from filmTop at the top to filmBottom at the bottom (drainage),
// times 1 + swirl x a pattern of unit RMS (8 hashed sine waves 6 mm long, the ripple code). Twin: ThinFilm.Thickness.
#define LS_FILM_SWIRL_K 10.4719755f   // 2 pi / 0.6 scene units
float LS_FilmThickness(LSCaps c, float3 pc) {
    float len = length(pc);
    float y = len > 1e-6f ? pc.y / len : 0.0f;
    float d = lerp(c.filmBottom, c.filmTop, 0.5f + 0.5f * y);
    if (c.filmSwirl > 0.0f) {
        uint seed = (uint)c.filmSeed;
        float s = 0.0f;
        [unroll]
        for (int i = 0; i < 8; i++) {
            float3 dir; float kk, ph;
            LS_WaveComponent(seed, i, LS_FILM_SWIRL_K, dir, kk, ph);
            s += sin(kk * dot(dir, pc) + ph);
        }
        d *= max(1.0f + c.filmSwirl * 0.5f * s, 0.0f);
    }
    return d;
}

// ------------------------------------------------------------------ non-metal with a grain or a thin film
// Same model as LS_EvalDielectric, with the anisotropic GGX (2D energy tables) and the film's
// reflectance in place of the Fresnel term. The plain versions above stay as they were for every other material.
float3 LS_EvalDielectricX(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    float3 f = float3(0.0f, 0.0f, 0.0f);
    if (v.z > 0.0f && l.z > 0.0f) {
        bool aniso = LS_IsAniso(m), film = LS_HasFilm(m);
        LSCaps c = LS_GetCaps(m);
        float d = 0.0f;
        if (film) d = LS_FilmThickness(c, LS_FilmPoint);
        if (lobes & LS_LOBE_SPECULAR) {
            float2 a = LS_AlphaXY(m);
            float3 h = normalize(v + l);
            float3 F;
            [branch]
            if (film) F = LS_FilmReflectance(c, dot(v, h), d);
            else      F = LS_Fresnel(dot(v, h), m.ior, m.fresnelExact > 0.5f).xxx;
            float G = 1.0f / (1.0f + LS_GGX_Lambda2(v, a) + LS_GGX_Lambda2(l, a));
            f += F * (LS_GGX_D2(h, a) * G / (4.0f * v.z * l.z));
            if (m.msScale > 0.0f)
                f += m.msScale * (1.0f - LS_E1At(m, v, aniso)) * (1.0f - LS_E1At(m, l, aniso)) / (LS_PI * max(1.0f - m.e1Avg, 1e-6f));
        }
        if (lobes & LS_LOBE_DIFFUSE) {
            float3 rho = white ? float3(1.0f, 1.0f, 1.0f) : m.albedo;
            float3 esv, esl, fint;
            [branch]
            if (film) { esv = LS_FilmEs(m, c, v.z, d); esl = LS_FilmEs(m, c, l.z, d); fint = LS_FilmFInt(m, c, d); }
            else      { esv = LS_EsAt(m, v, aniso).xxx; esl = LS_EsAt(m, l, aniso).xxx; fint = m.fInt.xxx; }
            float3 multi = rho / max(1.0f - rho * fint, 1e-6f);
            f += multi * (m.invEta2 * (1.0f - esv) * (1.0f - esl) * LS_Cn(m, v.z) * LS_Cn(m, l.z) * LS_EonWhite(v, l, m.diffuseRoughness));
        }
    }
    return f;
}

float LS_SpecularChanceX(LSMaterial m, float3 v, int lobes, bool white) {
    float p;
    if ((lobes & LS_LOBE_DIFFUSE) == 0) p = 1.0f;
    else if ((lobes & LS_LOBE_SPECULAR) == 0) p = 0.0f;
    else {
        float es;
        [branch]
        if (LS_HasFilm(m)) {
            LSCaps c = LS_GetCaps(m);
            float3 e = LS_FilmEs(m, c, v.z, LS_FilmThickness(c, LS_FilmPoint));
            es = (e.r + e.g + e.b) / 3.0f;
        } else es = LS_EsAt(m, v, LS_IsAniso(m));
        float d = (1.0f - es) * (white ? 1.0f : LS_Luminance(m.albedo));
        p = clamp(es / max(es + d, 1e-6f), 0.25f, 0.9f);
    }
    return p;
}

float LS_PdfDielectricX(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    float pdf = 0.0f;
    if (v.z > 0.0f && l.z > 0.0f) {
        float pSpec = LS_SpecularChanceX(m, v, lobes, white);
        if (pSpec > 0.0f) {
            float2 a = LS_AlphaXY(m);
            float3 h = normalize(v + l);
            pdf += pSpec * LS_GGX_D2(h, a) / ((1.0f + LS_GGX_Lambda2(v, a)) * 4.0f * v.z);
        }
        if (pSpec < 1.0f) pdf += (1.0f - pSpec) * l.z * LS_INV_PI;
    }
    return pdf;
}

bool LS_SampleDielectricX(LSMaterial m, float3 v, float3 u, int lobes, bool white, out float3 l) {
    l = float3(0.0f, 0.0f, 1.0f);
    bool ok = false;
    if (v.z > 0.0f) {
        if (u.x < LS_SpecularChanceX(m, v, lobes, white)) {
            float3 h = LS_SampleGGXVNDF2(v, LS_AlphaXY(m), u.y, u.z);
            l = 2.0f * dot(v, h) * h - v;
        } else {
            float r = sqrt(u.y);
            float phi = LS_TWO_PI * u.z;
            l = float3(r * cos(phi), r * sin(phi), sqrt(max(1.0f - u.y, 0.0f)));
        }
        ok = l.z > 0.0f;
    }
    return ok;
}

bool LS_UsesDielectricX(LSMaterial m) { return (LS_CapFlags(m) & (LS_CAP_ANISO | LS_CAP_FILM)) != 0; }

// ------------------------------------------------------------------ conductor with a thin film (anodized titanium, heat-tinted steel)
// The same GGX lobe as LS_EvalConductor, with the film's reflectance per color (LS_FilmReflectance: the Airy sum over the
// metal, ThinFilm.TableMetal) in place of the metal's Fresnel, at this point's film thickness. The light bouncing between
// microfacets uses the film's average reflectance at that thickness (slots 28-33). Probability and sampling: the plain conductor's.
float3 LS_FilmFavg(LSMaterial m, LSCaps c, float d) {
    float x = saturate(d / max(c.filmDMax, 1e-3f)) * (LS_FILM_POINTS - 1);
    int i = min((int)x, LS_FILM_POINTS - 2);
    float f = x - (float)i;
    int o = m.tableOffset + LS_SLOT_FILM * LS_TABLE_SIZE + i;
    return float3(lerp(_LS_MaterialTables[o], _LS_MaterialTables[o + 1], f),
                  lerp(_LS_MaterialTables[o + LS_FILM_POINTS], _LS_MaterialTables[o + LS_FILM_POINTS + 1], f),
                  lerp(_LS_MaterialTables[o + 2 * LS_FILM_POINTS], _LS_MaterialTables[o + 2 * LS_FILM_POINTS + 1], f));
}

float3 LS_EvalConductorFilm(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    if (v.z <= 0.0f || l.z <= 0.0f || (lobes & LS_LOBE_SPECULAR) == 0) return float3(0.0f, 0.0f, 0.0f);
    LSCaps c = LS_GetCaps(m);
    float d = LS_FilmThickness(c, LS_FilmPoint);
    float a2 = LS_Alpha(m.roughness); a2 *= a2;
    float3 h = normalize(v + l);
    float3 F = white ? float3(1.0f, 1.0f, 1.0f) : LS_FilmReflectance(c, dot(v, h), d);
    float D = LS_GGX_D(h.z, a2);
    float G = 1.0f / (1.0f + LS_GGX_Lambda(v.z, a2) + LS_GGX_Lambda(l.z, a2));
    float3 f = F * (D * G / (4.0f * v.z * l.z));
    if (max(m.msColor.r, max(m.msColor.g, m.msColor.b)) > 0.0f) {
        float3 ms = float3(1.0f, 1.0f, 1.0f);
        if (!white) {
            float3 fa = LS_FilmFavg(m, c, d);
            ms = fa * fa * m.e1Avg / max(1.0f - fa * (1.0f - m.e1Avg), 1e-6f);
        }
        f += ms * ((1.0f - LS_E1(m, v.z)) * (1.0f - LS_E1(m, l.z)) / (LS_PI * max(1.0f - m.e1Avg, 1e-6f)));
    }
    return f;
}

// Thin shell (soap bubble): a transmissive object that is only a film. Subsurface: a transmissive object walked inside.
bool LS_IsShell(LSMaterial m)      { return LS_Type(m) == LS_MAT_TRANSMISSIVE && (LS_CapFlags(m) & LS_CAP_FILM) != 0 && LS_GetCaps(m).filmMode == 1; }
bool LS_IsCoat(LSMaterial m)       { return LS_Type(m) == LS_MAT_TRANSMISSIVE && (LS_CapFlags(m) & LS_CAP_FILM) != 0 && LS_GetCaps(m).filmMode == 0; }   // a film on a clear body
bool LS_IsSubsurface(LSMaterial m) { return LS_Type(m) == LS_MAT_TRANSMISSIVE && (LS_CapFlags(m) & LS_CAP_SSS) != 0; }

// ------------------------------------------------------------------ dispatch by archetype (the base, no capabilities)
float3 LS_EvalBase(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    float3 f;
    int t = LS_Type(m);
    if (t == LS_MAT_CONDUCTOR) {   // if / else, never ?: (HLSL runs both sides of ?:)
        [branch]
        if (LS_HasFilm(m)) f = LS_EvalConductorFilm(m, v, l, lobes, white);   // anodized titanium, heat-tinted steel
        else {
            [branch]
            if (LS_IsAniso(m)) f = LS_EvalConductorX(m, v, l, lobes, white);
            else               f = LS_EvalConductor(m, v, l, lobes, white);
        }
    }
    else if (t == LS_MAT_TRANSMISSIVE) f = float3(0.0f, 0.0f, 0.0f);   // delta lobes only: LS_SampleInterface
    else {
        [branch]
        if (LS_UsesDielectricX(m)) f = LS_EvalDielectricX(m, v, l, lobes, white);
        else                       f = LS_EvalDielectric(m, v, l, lobes, white);
    }
    return f;
}

float LS_PdfBase(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    float p;
    int t = LS_Type(m);
    if (t == LS_MAT_CONDUCTOR) {
        [branch]
        if (LS_IsAniso(m)) p = LS_PdfConductorX(m, v, l);
        else               p = LS_PdfConductor(m, v, l);
    }
    else if (t == LS_MAT_TRANSMISSIVE) p = 0.0f;
    else {
        [branch]
        if (LS_UsesDielectricX(m)) p = LS_PdfDielectricX(m, v, l, lobes, white);
        else                       p = LS_PdfDielectric(m, v, l, lobes, white);
    }
    return p;
}

bool LS_SampleBase(LSMaterial m, float3 v, float3 u, int lobes, bool white, out float3 l) {
    bool ok;
    float3 dir;
    int t = LS_Type(m);
    if (t == LS_MAT_CONDUCTOR) {
        [branch]
        if (LS_IsAniso(m)) ok = LS_SampleConductorX(m, v, u, dir);
        else               ok = LS_SampleConductor(m, v, u, dir);
    }
    else if (t == LS_MAT_TRANSMISSIVE) { ok = false; dir = float3(0.0f, 0.0f, 1.0f); }
    else {
        [branch]
        if (LS_UsesDielectricX(m)) ok = LS_SampleDielectricX(m, v, u, lobes, white, dir);
        else                       ok = LS_SampleDielectric(m, v, u, lobes, white, dir);
    }
    l = dir;
    return ok;
}

// ------------------------------------------------------------------ capability: sheen
// f = w c N(v) N(l) S(v, l) + (1 - w Es(v)) (1 - w Es(l)) K(v) K(l) f_base(v, l). Es = the white fibers' albedo (slot 14),
// N = the lobe's scale (slot 15: 1 except where the fitted lobe would reflect more than it receives, at grazing angles for low
// roughness), K = energy per color (slots 17-19; slot 16 with white fibers over a white base, the furnace test). The fibers
// count as specular.
// The sheen tables are spaced densely toward grazing angles: entry k at cos(angle) = (k / (LS_TABLE_SIZE - 1))^2, where
// fibers of low roughness do all their reflecting. Twin: SheenModel_LIGHTING_SIMULATION_0.LookupSq.
float LS_TableSq(int offset, float mu) {
    float x = sqrt(saturate(mu)) * (LS_TABLE_SIZE - 1);
    int i = min((int)x, LS_TABLE_SIZE - 2);
    float f = x - (float)i;
    return lerp(_LS_MaterialTables[offset + i], _LS_MaterialTables[offset + i + 1], f);
}

float LS_SheenAlbedo(LSMaterial m, float mu) { return LS_TableSq(m.tableOffset + LS_SLOT_SHEEN * LS_TABLE_SIZE, mu); }
float LS_SheenScale(LSMaterial m, float mu)  { return LS_TableSq(m.tableOffset + (LS_SLOT_SHEEN + 1) * LS_TABLE_SIZE, mu); }

float3 LS_SheenK(LSMaterial m, float mu, bool white) {
    int o = m.tableOffset + (LS_SLOT_SHEEN + 2) * LS_TABLE_SIZE;
    float3 k;
    if (white) k = LS_TableSq(o, mu).xxx;
    else       k = float3(LS_TableSq(o + LS_TABLE_SIZE, mu), LS_TableSq(o + 2 * LS_TABLE_SIZE, mu), LS_TableSq(o + 3 * LS_TABLE_SIZE, mu));
    return k;
}

float3 LS_EvalSheen(LSMaterial m, LSCaps c, float3 v, float3 l, int lobes, bool white) {
    float3 f = float3(0.0f, 0.0f, 0.0f);
    if (v.z > 0.0f && l.z > 0.0f) {
        if (lobes & LS_LOBE_SPECULAR)
            f = c.sheenWeight * (white ? float3(1.0f, 1.0f, 1.0f) : c.sheenColor)
                * (LS_SheenBRDF(v, l, c.sheenAlpha) * LS_SheenScale(m, v.z) * LS_SheenScale(m, l.z));
        float av = 1.0f - c.sheenWeight * LS_SheenAlbedo(m, v.z);
        float al = 1.0f - c.sheenWeight * LS_SheenAlbedo(m, l.z);
        f += (av * al) * LS_SheenK(m, v.z, white) * LS_SheenK(m, l.z, white) * LS_EvalBase(m, v, l, lobes, white);
    }
    return f;
}

// Chance of sampling the fibers rather than the base: the fibers' albedo against what the base sends back
float LS_SheenChance(LSMaterial m, LSCaps c, float3 v, bool white) {
    float es = c.sheenWeight * LS_SheenAlbedo(m, v.z);
    float e = es * (white ? 1.0f : LS_Luminance(c.sheenColor));
    float b = (1.0f - es) * (white ? 1.0f : c.sheenBaseLum);
    return clamp(e / max(e + b, 1e-6f), 0.1f, 0.9f);
}

float LS_PdfSheen(LSMaterial m, LSCaps c, float3 v, float3 l, int lobes, bool white) {
    float p = 0.0f;
    if (v.z > 0.0f && l.z > 0.0f) {
        float ps = LS_SheenChance(m, c, v, white);
        p = ps * LS_SheenLobePdf(v, l, c.sheenAlpha) + (1.0f - ps) * LS_PdfBase(m, v, l, lobes, white);
    }
    return p;
}

bool LS_SampleSheen(LSMaterial m, LSCaps c, float3 v, float3 u, int lobes, bool white, out float3 l) {
    float ps = LS_SheenChance(m, c, v, white);
    bool ok;
    float3 dir;
    if (u.x < ps) ok = LS_SheenLobeSample(v, c.sheenAlpha, float3(u.x / ps, u.y, u.z), dir);
    else          ok = LS_SampleBase(m, v, float3((u.x - ps) / (1.0f - ps), u.y, u.z), lobes, white, dir);
    l = dir;
    return ok;
}

// ------------------------------------------------------------------ capability: clearcoat
// Cosine of a direction inside the coat (index n) for an outside direction at cosine mu (Snell's law)
float LS_CoatCos(float mu, float n) { return sqrt(max(1.0f - (1.0f - mu * mu) / (n * n), 0.0f)); }

float3 LS_EvalCoated(LSMaterial m, LSCaps c, float3 v, float3 l, int lobes, bool white) {
    float3 f = float3(0.0f, 0.0f, 0.0f);
    if (v.z > 0.0f && l.z > 0.0f) {
        LSMaterial coat = _LS_Materials[c.coatMat];
        LSMaterial under = _LS_Materials[c.underMat];
        if (c.coatWeight < 1.0f) f = (1.0f - c.coatWeight) * LS_EvalBase(m, v, l, lobes, white);   // uncoated share
        float3 fc = LS_EvalDielectric(coat, v, l, lobes & LS_LOBE_SPECULAR, white);                 // the coat's highlight
        // energy per color (table slots 3, 4, 5 of the coat layer); white furnace: the white-base table (slot 2)
        float3 Cv, Cl;
        if (white) { Cv = LS_Cn(coat, v.z).xxx; Cl = LS_Cn(coat, l.z).xxx; }
        else {
            int o = coat.tableOffset;
            Cv = float3(LS_Table(o + 3 * LS_TABLE_SIZE, v.z), LS_Table(o + 4 * LS_TABLE_SIZE, v.z), LS_Table(o + 5 * LS_TABLE_SIZE, v.z));
            Cl = float3(LS_Table(o + 3 * LS_TABLE_SIZE, l.z), LS_Table(o + 4 * LS_TABLE_SIZE, l.z), LS_Table(o + 5 * LS_TABLE_SIZE, l.z));
        }
        float3 k = coat.invEta2 * (1.0f - LS_Es(coat, v.z)) * (1.0f - LS_Es(coat, l.z)) * Cv * Cl;
        float3 T = white ? float3(1.0f, 1.0f, 1.0f)
                         : exp(-c.coatTau * (1.0f / max(LS_CoatCos(v.z, c.coatIor), 1e-4f) + 1.0f / max(LS_CoatCos(l.z, c.coatIor), 1e-4f)));
        float3 M = white ? c.coatMultiWhite.xxx : c.coatMulti;
        f += c.coatWeight * (fc + (k * T * M) * LS_EvalBase(under, v, l, lobes, white));
    }
    return f;
}

// Chance of sampling the coat's highlight rather than the base: the coat's albedo against what the base sends back
float LS_CoatChance(LSMaterial coat, LSCaps c, float3 v, bool white) {
    float e = c.coatWeight * LS_Es(coat, v.z);
    float b = (1.0f - e) * (white ? 1.0f : c.coatBaseLum);
    return clamp(e / max(e + b, 1e-6f), 0.1f, 0.9f);
}

float LS_PdfCoated(LSMaterial m, LSCaps c, float3 v, float3 l, int lobes, bool white) {
    float p = 0.0f;
    if (v.z > 0.0f && l.z > 0.0f) {
        LSMaterial coat = _LS_Materials[c.coatMat];
        LSMaterial under = _LS_Materials[c.underMat];
        float pc = LS_CoatChance(coat, c, v, white);
        p = pc * LS_PdfDielectric(coat, v, l, LS_LOBE_SPECULAR, white) + (1.0f - pc) * LS_PdfBase(under, v, l, lobes, white);
    }
    return p;
}

bool LS_SampleCoated(LSMaterial m, LSCaps c, float3 v, float3 u, int lobes, bool white, out float3 l) {
    LSMaterial coat = _LS_Materials[c.coatMat];
    LSMaterial under = _LS_Materials[c.underMat];
    float pc = LS_CoatChance(coat, c, v, white);
    bool ok;
    float3 dir;
    if (u.x < pc) ok = LS_SampleDielectric(coat, v, float3(0.0f, u.y, u.z), LS_LOBE_SPECULAR, white, dir);
    else          ok = LS_SampleBase(under, v, float3((u.x - pc) / (1.0f - pc), u.y, u.z), lobes, white, dir);
    l = dir;
    return ok;
}

// ------------------------------------------------------------------ capability: emission
// Radiance leaving a glowing surface toward a direction at cosine mu from its normal. Under a clear coat the light
// crosses the coat once (the coat's reflection and tint); the share the coat reflects back down is not re-added.
float3 LS_Emitted(LSMaterial m, float mu) {
    LSCaps c = LS_GetCaps(m);
    mu = saturate(mu);
    float3 L = c.emit * (c.emitExponent > 0.0f ? pow(max(mu, 1e-8f), c.emitExponent) : 1.0f);
    if ((LS_CapFlags(m) & LS_CAP_COAT) != 0) {
        LSMaterial coat = _LS_Materials[c.coatMat];
        L *= (1.0f - c.coatWeight) + c.coatWeight * (1.0f - LS_Es(coat, mu)) * exp(-c.coatTau / max(LS_CoatCos(mu, c.coatIor), 1e-4f));
    }
    return L;
}

bool LS_GlowsAtSurface(LSMaterial m) { return (LS_CapFlags(m) & LS_CAP_EMISSION) != 0 && LS_Type(m) != LS_MAT_TRANSMISSIVE; }

// Glow inside a transmissive body, per scene unit of path (0 when it does not glow)
float3 LS_BodyGlow(LSMaterial m) { return (LS_CapFlags(m) & LS_CAP_EMISSION) != 0 ? LS_GetCaps(m).emit : float3(0.0f, 0.0f, 0.0f); }

// ------------------------------------------------------------------ capability: pattern (#7)
// A second material painted onto this one, fixed to the object. LS_PatternMask(c, pc) = the share m (0 to 1) of the second
// material at pc (scene units from the object's center). The renderer takes the second material with probability m at
// each hit, so the image converges to the exact mix (1 - m) f_first + m f_second. Twin: PatternMath_LIGHTING_SIMULATION_0
// (C#): same hash, same steps; it also solves the edges so that the mean share equals the coverage setting.
//   Noise: Perlin's improved gradient noise (2002), 12 edge gradients picked by a PCG hash of the lattice point and the seed.
//   Fbm: 4 octaves, each with its own seed and offset; x LS_PAT_FBM_NORM it has standard deviation 1.
//   Veins / rings: 2 x the distance from s = (q . axis, or the distance from the axis line) + turbulence x fbm(q / 4) to the
//   nearest whole number (the wander bends smoothly over about 4 spacings, its finer octaves add detail); patches: noise +
//   turbulence x the finer octaves; speckles: grains (cells of random points), each one material; cracks: the borders
//   between grains (F2 - F1).
#define LS_PAT_VEINS    0
#define LS_PAT_RINGS    1
#define LS_PAT_PATCHES  2
#define LS_PAT_SPECKLES 3
#define LS_PAT_CRACKS   4
#define LS_PAT_FBM_NORM 3.2131f   // 1 / standard deviation of LS_PatFbm (PatternMath.FbmNorm)
#define LS_PAT_WANDER   0.25f     // veins and rings wander on a noise 4 times coarser than their spacing (PatternMath.Wander)

bool LS_HasPattern(LSMaterial m) { return (LS_CapFlags(m) & LS_CAP_PATTERN) != 0; }

uint LS_PatCell(int3 c, uint sh) { return LS_Hash((uint)c.x + LS_Hash((uint)c.y + LS_Hash((uint)c.z + sh))); }

float LS_PatGrad(uint hc, float3 f) {
    uint k = hc & 15u;
    float u = k < 8u ? f.x : f.y;
    float v = k < 4u ? f.y : ((k == 12u || k == 14u) ? f.x : f.z);
    return ((k & 1u) == 0u ? u : -u) + ((k & 2u) == 0u ? v : -v);
}

float LS_PatNoise(float3 q, uint sh) {
    float3 fl = floor(q);
    int3 c = (int3)fl;
    float3 f = q - fl;
    float3 w = f * f * f * (f * (f * 6.0f - 15.0f) + 10.0f);
    float n000 = LS_PatGrad(LS_PatCell(c, sh), f);
    float n100 = LS_PatGrad(LS_PatCell(c + int3(1, 0, 0), sh), f - float3(1.0f, 0.0f, 0.0f));
    float n010 = LS_PatGrad(LS_PatCell(c + int3(0, 1, 0), sh), f - float3(0.0f, 1.0f, 0.0f));
    float n110 = LS_PatGrad(LS_PatCell(c + int3(1, 1, 0), sh), f - float3(1.0f, 1.0f, 0.0f));
    float n001 = LS_PatGrad(LS_PatCell(c + int3(0, 0, 1), sh), f - float3(0.0f, 0.0f, 1.0f));
    float n101 = LS_PatGrad(LS_PatCell(c + int3(1, 0, 1), sh), f - float3(1.0f, 0.0f, 1.0f));
    float n011 = LS_PatGrad(LS_PatCell(c + int3(0, 1, 1), sh), f - float3(0.0f, 1.0f, 1.0f));
    float n111 = LS_PatGrad(LS_PatCell(c + int3(1, 1, 1), sh), f - float3(1.0f, 1.0f, 1.0f));
    return lerp(lerp(lerp(n000, n100, w.x), lerp(n010, n110, w.x), w.y),
                lerp(lerp(n001, n101, w.x), lerp(n011, n111, w.x), w.y), w.z);
}

// Sum of the 4 octaves; first = the first octave alone
float LS_PatFbm(float3 q, uint sh, out float first) {
    float s = 0.0f, a = 1.0f, k = 1.0f;
    first = 0.0f;
    [loop]
    for (int o = 0; o < 4; o++) {
        float n = LS_PatNoise(q * k + (float)o * float3(0.5317f, 0.2913f, 0.7871f), sh + (uint)o * 1013904223u);
        if (o == 0) first = n;
        s += a * n;
        a *= 0.5f;
        k *= 2.0f;
    }
    return s;
}

// The two nearest grain points (distances d1 <= d2) and whether their grains are the second material (a1, a2: 1 or 0).
// jitter 0 = points at the cell centers, 1 = anywhere in the cell.
void LS_PatCells(float3 q, uint sh, float jitter, float cover, out float d1, out float d2, out float a1, out float a2) {
    float3 fl = floor(q);
    int3 c = (int3)fl;
    float3 f = q - fl;
    d1 = 1e9f; d2 = 1e9f; a1 = 0.0f; a2 = 0.0f;
    [loop]
    for (uint k = 0u; k < 27u; k++) {
        int3 o = int3((int)(k % 3u) - 1, (int)((k / 3u) % 3u) - 1, (int)(k / 9u) - 1);   // uint: fxc warns that signed divides are slow
        uint hc = LS_PatCell(c + o, sh);
        float3 pt = float3(o) + 0.5f + jitter * (float3(LS_HashU(hc), LS_HashU(hc + 1u), LS_HashU(hc + 2u)) - 0.5f);
        float dd = length(pt - f);
        float a = LS_HashU(hc + 3u) < cover ? 1.0f : 0.0f;
        if (dd < d1) { d2 = d1; a2 = a1; d1 = dd; a1 = a; }
        else if (dd < d2) { d2 = dd; a2 = a; }
    }
}

// smoothstep(a, b, x); a hard step at a when b <= a
float LS_PatRamp(float a, float b, float x) { return b > a ? smoothstep(a, b, x) : (x >= a ? 1.0f : 0.0f); }

float LS_PatternMask(LSCaps c, float3 pc) {
    float3 q = pc * c.patternFreq;
    uint sh = (uint)c.patternSeed;
    float first;
    float m;
    [branch]
    if (c.patternType <= LS_PAT_RINGS) {
        float dt = dot(q, c.patternAxis);
        float s = dt;
        if (c.patternType == LS_PAT_RINGS) s = length(q - dt * c.patternAxis);
        [branch]
        if (c.patternTurb > 0.0f) s += c.patternTurb * LS_PAT_FBM_NORM * LS_PatFbm(q * LS_PAT_WANDER, sh, first);
        float d = abs(frac(s + 0.5f) - 0.5f) * 2.0f;   // 0 on a vein's line (a ring), 1 midway between two
        m = 1.0f - LS_PatRamp(c.patternEdge0, c.patternEdge1, d);
    } else if (c.patternType == LS_PAT_PATCHES) {
        float full = LS_PatFbm(q, sh, first);
        m = LS_PatRamp(c.patternEdge0, c.patternEdge1, first + c.patternTurb * (full - first));
    } else {
        float d1, d2, a1, a2;
        LS_PatCells(q, sh, c.patternTurb, c.patternCover, d1, d2, a1, a2);
        float sm = LS_PatRamp(c.patternEdge0, c.patternEdge1, d2 - d1);
        if (c.patternType == LS_PAT_SPECKLES) m = a1 == a2 ? a1 : (a1 > 0.5f ? 0.5f + 0.5f * sm : 0.5f - 0.5f * sm);
        else                                  m = 1.0f - sm;
    }
    return m;
}

// ------------------------------------------------------------------ dispatch with capabilities (what the renderer calls)
float3 LS_Eval(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    float3 f;
    if ((LS_CapFlags(m) & LS_CAP_COAT) != 0) f = LS_EvalCoated(m, LS_GetCaps(m), v, l, lobes, white);
    else if ((LS_CapFlags(m) & LS_CAP_SHEEN) != 0) f = LS_EvalSheen(m, LS_GetCaps(m), v, l, lobes, white);
    else                                     f = LS_EvalBase(m, v, l, lobes, white);
    return f;
}

float LS_Pdf(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    float p;
    if ((LS_CapFlags(m) & LS_CAP_COAT) != 0) p = LS_PdfCoated(m, LS_GetCaps(m), v, l, lobes, white);
    else if ((LS_CapFlags(m) & LS_CAP_SHEEN) != 0) p = LS_PdfSheen(m, LS_GetCaps(m), v, l, lobes, white);
    else                                     p = LS_PdfBase(m, v, l, lobes, white);
    return p;
}

// u = three uniform random numbers in [0, 1). Returns false when the sample goes below the surface.
bool LS_Sample(LSMaterial m, float3 v, float3 u, int lobes, bool white, out float3 l) {
    bool ok;
    float3 dir;
    if ((LS_CapFlags(m) & LS_CAP_COAT) != 0) ok = LS_SampleCoated(m, LS_GetCaps(m), v, u, lobes, white, dir);
    else if ((LS_CapFlags(m) & LS_CAP_SHEEN) != 0) ok = LS_SampleSheen(m, LS_GetCaps(m), v, u, lobes, white, dir);
    else                                     ok = LS_SampleBase(m, v, u, lobes, white, dir);
    l = dir;
    return ok;
}

// Fresnel reflectance at a given cosine for any archetype (data views)
float3 LS_FresnelAt(LSMaterial m, float cosI) {
    float3 F;
    int t = LS_Type(m);
    [branch]
    if ((LS_CapFlags(m) & LS_CAP_FILM) != 0) {
        LSCaps c = LS_GetCaps(m);
        F = LS_FilmReflectance(c, cosI, LS_FilmThickness(c, LS_FilmPoint));
    }
    else if (t == LS_MAT_CONDUCTOR)         F = LS_FresnelConductor(cosI, m.eta, m.extinction);
    else if (t == LS_MAT_TRANSMISSIVE) F = float3(LS_FresnelExact(cosI, m.eta.x), LS_FresnelExact(cosI, m.eta.y), LS_FresnelExact(cosI, m.eta.z));
    else                               F = LS_Fresnel(cosI, m.ior, m.fresnelExact > 0.5f).xxx;
    return F;
}

#endif
