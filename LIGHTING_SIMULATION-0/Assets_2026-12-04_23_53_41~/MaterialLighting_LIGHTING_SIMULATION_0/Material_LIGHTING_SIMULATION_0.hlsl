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

// Capability values of one material. Must match MaterialBase_LIGHTING_SIMULATION_0.CapsGpu (64 bytes).
#define LS_CAP_EMISSION 1
#define LS_CAP_COAT     2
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
};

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

// ------------------------------------------------------------------ dispatch by archetype (the base, no capabilities)
float3 LS_EvalBase(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    float3 f;
    int t = LS_Type(m);
    if (t == LS_MAT_CONDUCTOR)         f = LS_EvalConductor(m, v, l, lobes, white);
    else if (t == LS_MAT_TRANSMISSIVE) f = float3(0.0f, 0.0f, 0.0f);   // delta lobes only: LS_SampleInterface
    else                               f = LS_EvalDielectric(m, v, l, lobes, white);
    return f;
}

float LS_PdfBase(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    float p;
    int t = LS_Type(m);
    if (t == LS_MAT_CONDUCTOR)         p = LS_PdfConductor(m, v, l);
    else if (t == LS_MAT_TRANSMISSIVE) p = 0.0f;
    else                               p = LS_PdfDielectric(m, v, l, lobes, white);
    return p;
}

bool LS_SampleBase(LSMaterial m, float3 v, float3 u, int lobes, bool white, out float3 l) {
    bool ok;
    float3 dir;
    int t = LS_Type(m);
    if (t == LS_MAT_CONDUCTOR)         ok = LS_SampleConductor(m, v, u, dir);
    else if (t == LS_MAT_TRANSMISSIVE) { ok = false; dir = float3(0.0f, 0.0f, 1.0f); }
    else                               ok = LS_SampleDielectric(m, v, u, lobes, white, dir);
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

// ------------------------------------------------------------------ dispatch with capabilities (what the renderer calls)
float3 LS_Eval(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    float3 f;
    if ((LS_CapFlags(m) & LS_CAP_COAT) != 0) f = LS_EvalCoated(m, LS_GetCaps(m), v, l, lobes, white);
    else                                     f = LS_EvalBase(m, v, l, lobes, white);
    return f;
}

float LS_Pdf(LSMaterial m, float3 v, float3 l, int lobes, bool white) {
    float p;
    if ((LS_CapFlags(m) & LS_CAP_COAT) != 0) p = LS_PdfCoated(m, LS_GetCaps(m), v, l, lobes, white);
    else                                     p = LS_PdfBase(m, v, l, lobes, white);
    return p;
}

// u = three uniform random numbers in [0, 1). Returns false when the sample goes below the surface.
bool LS_Sample(LSMaterial m, float3 v, float3 u, int lobes, bool white, out float3 l) {
    bool ok;
    float3 dir;
    if ((LS_CapFlags(m) & LS_CAP_COAT) != 0) ok = LS_SampleCoated(m, LS_GetCaps(m), v, u, lobes, white, dir);
    else                                     ok = LS_SampleBase(m, v, u, lobes, white, dir);
    l = dir;
    return ok;
}

// Fresnel reflectance at a given cosine for any archetype (data views)
float3 LS_FresnelAt(LSMaterial m, float cosI) {
    float3 F;
    int t = LS_Type(m);
    if (t == LS_MAT_CONDUCTOR)         F = LS_FresnelConductor(cosI, m.eta, m.extinction);
    else if (t == LS_MAT_TRANSMISSIVE) F = float3(LS_FresnelExact(cosI, m.eta.x), LS_FresnelExact(cosI, m.eta.y), LS_FresnelExact(cosI, m.eta.z));
    else                               F = LS_Fresnel(cosI, m.ior, m.fresnelExact > 0.5f).xxx;
    return F;
}

#endif
