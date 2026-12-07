using System;

// MaterialMath_LIGHTING_SIMULATION_0: the material formulas in plain C# (no Unity types), the twin of
// Material_LIGHTING_SIMULATION_0.hlsl. The material asset files use it to precompute the tables the shader reads and the
// validation numbers shown in the Inspector. Any change of a formula here must be made in the .hlsl too (and back).
// Written in plain C# 5 so it can also be tested outside Unity.
//
// Frames: local frame of the surface point, z = normal. v = toward the viewer, l = toward the light, both away from the surface.
public static class MaterialMath_LIGHTING_SIMULATION_0
{
    public const int TableSize = 32;           // entries per table, cos(angle) = 0 .. 1 (must match LS_TABLE_SIZE in the .hlsl)
    public const double MinRoughness = 0.02;   // GGX alpha = 0.0004: near-mirror, still a finite lobe
    public const double MinMu = 1e-3;          // table entry 0 is taken at this cosine (89.94 deg)

    // ------------------------------------------------------------------ Fresnel
    public static double F0FromIor(double n) { double r = (n - 1.0) / (n + 1.0); return r * r; }

    // Exact unpolarized Fresnel reflectance, light in air (index 1) arriving on a medium of index n.
    public static double FresnelExact(double cosI, double n)
    {
        cosI = Math.Max(0.0, Math.Min(1.0, cosI));
        double sinT2 = (1.0 - cosI * cosI) / (n * n);
        if (sinT2 >= 1.0) return 1.0;
        double cosT = Math.Sqrt(1.0 - sinT2);
        double rs = (cosI - n * cosT) / (cosI + n * cosT);
        double rp = (n * cosI - cosT) / (n * cosI + cosT);
        return 0.5 * (rs * rs + rp * rp);
    }

    public static double FresnelSchlick(double cosI, double f0)
    {
        double m = 1.0 - Math.Max(0.0, Math.Min(1.0, cosI));
        return f0 + (1.0 - f0) * m * m * m * m * m;
    }

    public static double Fresnel(double cosI, double n, bool exact)
    {
        return exact ? FresnelExact(cosI, n) : FresnelSchlick(cosI, F0FromIor(n));
    }

    // Hemispherical average 2 * integral F(mu) mu dmu (light arriving from all directions, cosine weighted)
    public static double FresnelAverage(double n, bool exact)
    {
        const int steps = 1024;
        double sum = 0.0;
        for (int i = 0; i < steps; i++)
        {
            double mu = (i + 0.5) / steps;
            sum += Fresnel(mu, n, exact) * mu;
        }
        return 2.0 * sum / steps;
    }

    // Exact unpolarized Fresnel reflectance of a CONDUCTOR (metal), complex index n + i k, light arriving from air.
    // Closed form of the complex Fresnel equations (e.g. pbrt / Born & Wolf). k = 0 gives the dielectric result.
    public static double FresnelConductor(double cosI, double n, double k)
    {
        cosI = Math.Max(0.0, Math.Min(1.0, cosI));
        double c2 = cosI * cosI, s2 = 1.0 - c2;
        double n2 = n * n, k2 = k * k;
        double t0 = n2 - k2 - s2;
        double a2b2 = Math.Sqrt(t0 * t0 + 4.0 * n2 * k2);
        double a = Math.Sqrt(Math.Max(0.5 * (a2b2 + t0), 0.0));
        double t1 = a2b2 + c2, t2 = 2.0 * a * cosI;
        double rs = (t1 - t2) / (t1 + t2);
        double t3 = c2 * a2b2 + s2 * s2, t4 = t2 * s2;
        double rp = rs * (t3 - t4) / (t3 + t4);
        return 0.5 * (rs + rp);
    }

    // Reflectance of a metal at normal incidence
    public static double F0Conductor(double n, double k) { return ((n - 1.0) * (n - 1.0) + k * k) / ((n + 1.0) * (n + 1.0) + k * k); }

    public static double FresnelConductorAverage(double n, double k)
    {
        const int steps = 1024;
        double sum = 0.0;
        for (int i = 0; i < steps; i++)
        {
            double mu = (i + 0.5) / steps;
            sum += FresnelConductor(mu, n, k) * mu;
        }
        return 2.0 * sum / steps;
    }

    // ------------------------------------------------------------------ transmissive (smooth boundary)
    // Refraction of the unit direction d (toward the surface) at a surface whose unit normal n faces d (dot(d, n) < 0).
    // eta = n_in / n_out. Returns false under total internal reflection. Same formula as HLSL refract().
    public static bool Refract(double dx, double dy, double dz, double nx, double ny, double nz, double eta,
                               out double tx, out double ty, out double tz)
    {
        double cosI = -(dx * nx + dy * ny + dz * nz);
        double k = 1.0 - eta * eta * (1.0 - cosI * cosI);
        tx = 0.0; ty = 0.0; tz = 0.0;
        if (k < 0.0) return false;
        double b = eta * cosI - Math.Sqrt(k);
        tx = eta * dx + b * nx;
        ty = eta * dy + b * ny;
        tz = eta * dz + b * nz;
        return true;
    }

    // A flat slab with two smooth surfaces (surface reflectance R) and internal transmittance A, all internal reflections
    // included: what it reflects and what it lets through. A clear slab (A = 1) gives reflectance + transmittance = 1.
    public static void Slab(double R, double A, out double reflectance, out double transmittance)
    {
        double denom = 1.0 - R * R * A * A;
        reflectance = R + (1.0 - R) * (1.0 - R) * R * A * A / denom;
        transmittance = (1.0 - R) * (1.0 - R) * A / denom;
    }

    // Thin air crack inside a body of index nBody (same as LS_SheetReflectance): a clear slab of air, 2R / (1 + R).
    public static double SheetReflectance(double cosI, double nBody)
    {
        double R = FresnelExact(cosI, 1.0 / nBody);
        return 2.0 * R / (1.0 + R);
    }

    // Single-scattering albedo of a rough interface (n1 on the side of the light, n2 beyond), viewer at cosine mu:
    // the share of the light (flux, without the n^2 radiance factor) that the GPU sampler LS_SampleInterface keeps,
    // averaged exactly over the Fresnel choice and on a grid over the visible microfacet normals. The rest is light that
    // would bounce between microfacets; the GPU divides each frosted crossing by this value so the surface keeps all the
    // light, as a real (multiple-scattering) surface does.
    public static double RoughInterfaceAlbedo(double mu, double n1, double n2, double roughness, int grid)
    {
        double alpha = Alpha(roughness), a2 = alpha * alpha;
        mu = Math.Max(mu, MinMu);
        double vx = Math.Sqrt(Math.Max(0.0, 1.0 - mu * mu)), vz = mu;
        double sum = 0.0;
        for (int i = 0; i < grid; i++)
            for (int j = 0; j < grid; j++)
            {
                double hx, hy, hz;
                SampleGgxVndf(vx, 0.0, vz, alpha, (i + 0.5) / grid, (j + 0.5) / grid, out hx, out hy, out hz);
                double c = vx * hx + vz * hz;
                if (c <= 0.0) continue;
                double F = FresnelExact(c, n2 / n1);
                double rz = 2.0 * c * hz - vz;   // mirror of v about h
                if (rz > 0.0) sum += F / (1.0 + GgxLambda(rz, a2));
                double tx, ty, tz;
                if (F < 1.0 && Refract(-vx, 0.0, -vz, hx, hy, hz, n1 / n2, out tx, out ty, out tz) && tz < 0.0)
                    sum += (1.0 - F) / (1.0 + GgxLambda(-tz, a2));
            }
        return sum / (grid * grid);
    }

    // Cosine of the Henyey-Greenstein scattering angle for a uniform random u (same as LS_SampleHG).
    public static double SampleHGCos(double g, double u)
    {
        double c;
        if (Math.Abs(g) < 1e-3) c = 1.0 - 2.0 * u;
        else
        {
            double s = (1.0 - g * g) / (1.0 - g + 2.0 * g * u);
            c = (1.0 + g * g - s * s) / (2.0 * g);
        }
        return Math.Max(-1.0, Math.Min(1.0, c));
    }

    // ------------------------------------------------------------------ dispersion (gems)
    // Index per color from the index n_d (587.6 nm, helium d line) and the Abbe number V_d = (n_d - 1) / (n_F - n_C):
    // the two-term Cauchy curve n(lambda) = A + B / lambda^2 through n_d with exactly that n_F - n_C.
    // Against the measured (Sellmeier) curves it is within 1e-4 for crown glass and 6e-4 for diamond in the visible (G13).
    public const double LambdaD = 0.5875618, LambdaF = 0.4861327, LambdaC = 0.6562725;   // micrometres
    // The wavelength that stands for each color channel: the dominant wavelengths of the sRGB primaries (R, G, B).
    public static readonly double[] ChannelLambda = { 0.611, 0.549, 0.464 };

    public static double CauchyIndex(double nd, double abbe, double lambdaUm)
    {
        if (abbe <= 0.0) return nd;
        double B = (nd - 1.0) / (abbe * (1.0 / (LambdaF * LambdaF) - 1.0 / (LambdaC * LambdaC)));
        double A = nd - B / (LambdaD * LambdaD);
        return A + B / (lambdaUm * lambdaUm);
    }

    // ------------------------------------------------------------------ wave surface (rippled water)
    // Same surface as LS_WaveNormal in the .hlsl: WaveComponents sine waves in 3D, each with a direction, a wave number
    // (0.6 to 1.4 x the mean) and a phase drawn from an integer hash of the seed. Integer hashing gives the same pattern
    // on the GPU and here.
    public const int WaveComponents = 8;   // LS_WAVES

    public static uint PcgHash(uint v)
    {
        unchecked
        {
            uint s = v * 747796405u + 2891336453u;
            uint w = ((s >> (int)((s >> 28) + 4u)) ^ s) * 277803737u;
            return (w >> 22) ^ w;
        }
    }

    private static double HashU(uint v) { return (PcgHash(v) >> 8) * (1.0 / 16777216.0); }

    public static void WaveComponent(uint seed, int i, double kMean, out double dx, out double dy, out double dz, out double k, out double phase)
    {
        uint b = unchecked(PcgHash(seed) + (uint)i * 4u);
        double y = 1.0 - 2.0 * HashU(b);
        double r = Math.Sqrt(Math.Max(0.0, 1.0 - y * y));
        double ph = 2.0 * Math.PI * HashU(unchecked(b + 1u));
        dx = r * Math.Cos(ph); dy = y; dz = r * Math.Sin(ph);
        k = kMean * (0.6 + 0.8 * HashU(unchecked(b + 2u)));
        phase = 2.0 * Math.PI * HashU(unchecked(b + 3u));
    }

    // Tilted normal of the wave surface. n = unit normal on the side the ray arrives from, p = the point measured from the
    // object's center, side = +1 when n points out of the object, -1 when it points in. amp = amplitude of each component.
    public static void WaveNormal(double nx, double ny, double nz, double px, double py, double pz, double side,
                                  double amp, double kMean, uint seed, out double ox, out double oy, out double oz)
    {
        double gx = 0.0, gy = 0.0, gz = 0.0;
        for (int i = 0; i < WaveComponents; i++)
        {
            double dx, dy, dz, k, phase;
            WaveComponent(seed, i, kMean, out dx, out dy, out dz, out k, out phase);
            double c = amp * k * Math.Cos(k * (dx * px + dy * py + dz * pz) + phase);
            gx += c * dx; gy += c * dy; gz += c * dz;
        }
        double gn = gx * nx + gy * ny + gz * nz;
        ox = nx - side * (gx - gn * nx); oy = ny - side * (gy - gn * ny); oz = nz - side * (gz - gn * nz);
        double l = Math.Sqrt(ox * ox + oy * oy + oz * oz);
        ox /= l; oy /= l; oz /= l;
    }

    // RMS slope of the wave surface over a whole sphere: each component adds (a k)^2 / 3 to the mean square slope
    // (1/2 from the sine squared, 2/3 from the share of its direction that lies along the surface).
    public static double WaveRmsSlope(double amp, double kMean, uint seed)
    {
        double s = 0.0;
        for (int i = 0; i < WaveComponents; i++)
        {
            double dx, dy, dz, k, phase;
            WaveComponent(seed, i, kMean, out dx, out dy, out dz, out k, out phase);
            s += amp * amp * k * k / 3.0;
        }
        return Math.Sqrt(s);
    }

    // ------------------------------------------------------------------ GGX
    public static double Alpha(double roughness)
    {
        double r = Math.Max(MinRoughness, Math.Min(1.0, roughness));
        return r * r;
    }

    public static double GgxLambda(double nox, double a2)
    {
        double c2 = Math.Max(nox * nox, 1e-12);
        double tan2 = (1.0 - c2) / c2;
        return 0.5 * (-1.0 + Math.Sqrt(1.0 + a2 * tan2));
    }

    // Visible-normal sampling (Heitz 2018). Returns the microfacet normal h.
    public static void SampleGgxVndf(double vx, double vy, double vz, double alpha, double u1, double u2,
                                     out double hx, out double hy, out double hz)
    {
        double Vx = alpha * vx, Vy = alpha * vy, Vz = vz;
        double len = Math.Sqrt(Vx * Vx + Vy * Vy + Vz * Vz);
        Vx /= len; Vy /= len; Vz /= len;
        double lensq = Vx * Vx + Vy * Vy;
        double T1x = 1.0, T1y = 0.0, T1z = 0.0;
        if (lensq > 0.0) { double il = 1.0 / Math.Sqrt(lensq); T1x = -Vy * il; T1y = Vx * il; T1z = 0.0; }
        double T2x = Vy * T1z - Vz * T1y, T2y = Vz * T1x - Vx * T1z, T2z = Vx * T1y - Vy * T1x;
        double r = Math.Sqrt(u1), phi = 2.0 * Math.PI * u2;
        double t1 = r * Math.Cos(phi), t2 = r * Math.Sin(phi);
        double s = 0.5 * (1.0 + Vz);
        t2 = (1.0 - s) * Math.Sqrt(Math.Max(1.0 - t1 * t1, 0.0)) + s * t2;
        double t3 = Math.Sqrt(Math.Max(1.0 - t1 * t1 - t2 * t2, 0.0));
        double nx = t1 * T1x + t2 * T2x + t3 * Vx;
        double ny = t1 * T1y + t2 * T2y + t3 * Vy;
        double nz = t1 * T1z + t2 * T2z + t3 * Vz;
        hx = alpha * nx; hy = alpha * ny; hz = Math.Max(nz, 1e-6);
        double hl = Math.Sqrt(hx * hx + hy * hy + hz * hz);
        hx /= hl; hy /= hl; hz /= hl;
    }

    // Directional albedo of the single-scattering GGX reflection for a viewer at cosine mu:
    // integral of f_spec(v, l) cos(l) over the hemisphere. withFresnel = false gives F = 1 (used for multiple scattering).
    // Estimated with n x n stratified visible-normal samples: each sample weighs F(v.h) G2 / G1.
    public static double SpecularAlbedo(double mu, double roughness, double ior, bool exact, bool withFresnel, int n)
    {
        mu = Math.Max(mu, MinMu);
        double vx = Math.Sqrt(1.0 - mu * mu), vy = 0.0, vz = mu;
        double alpha = Alpha(roughness), a2 = alpha * alpha;
        double lv = GgxLambda(vz, a2);
        double sum = 0.0;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double hx, hy, hz;
                double ti = (i + 0.5) / n, tw = 2.0 * (1.0 - ti);   // u1 grid packed toward the GGX tail (u1 = 1): 30x more accurate
                SampleGgxVndf(vx, vy, vz, alpha, 1.0 - (1.0 - ti) * (1.0 - ti), (j + 0.5) / n, out hx, out hy, out hz);
                double voh = vx * hx + vy * hy + vz * hz;
                double lz = 2.0 * voh * hz - vz;
                if (lz <= 0.0) continue;
                double F = withFresnel ? Fresnel(voh, ior, exact) : 1.0;
                sum += tw * F * (1.0 + lv) / (1.0 + lv + GgxLambda(lz, a2));
            }
        return sum / (n * n);
    }

    // Same for a metal, per color channel (complex index nRgb + i kRgb): result[c] = single-scatter reflectance of channel c.
    public static void SpecularAlbedoConductor(double mu, double roughness, double[] nRgb, double[] kRgb, int n, double[] result)
    {
        mu = Math.Max(mu, MinMu);
        double vx = Math.Sqrt(1.0 - mu * mu), vy = 0.0, vz = mu;
        double alpha = Alpha(roughness), a2 = alpha * alpha;
        double lv = GgxLambda(vz, a2);
        double s0 = 0.0, s1 = 0.0, s2 = 0.0;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double hx, hy, hz;
                double ti = (i + 0.5) / n, tw = 2.0 * (1.0 - ti);   // u1 grid packed toward the GGX tail (u1 = 1): 30x more accurate
                SampleGgxVndf(vx, vy, vz, alpha, 1.0 - (1.0 - ti) * (1.0 - ti), (j + 0.5) / n, out hx, out hy, out hz);
                double voh = vx * hx + vy * hy + vz * hz;
                double lz = 2.0 * voh * hz - vz;
                if (lz <= 0.0) continue;
                double g = tw * (1.0 + lv) / (1.0 + lv + GgxLambda(lz, a2));
                s0 += FresnelConductor(voh, nRgb[0], kRgb[0]) * g;
                s1 += FresnelConductor(voh, nRgb[1], kRgb[1]) * g;
                s2 += FresnelConductor(voh, nRgb[2], kRgb[2]) * g;
            }
        result[0] = s0 / (n * n);
        result[1] = s1 / (n * n);
        result[2] = s2 / (n * n);
    }

    // ------------------------------------------------------------------ EON diffuse (energy-preserving Oren-Nayar)
    // Portsmouth, Kutz, Hill 2024, "EON: A practical energy-preserving rough diffuse BRDF" (used by OpenPBR).
    // r = diffuse roughness 0..1. r = 0 is Lambert. Here with albedo 1: its directional albedo is 1 at every angle.
    public const double FonC1 = 0.5 - 2.0 / (3.0 * Math.PI);
    public const double FonC2 = 2.0 / 3.0 - 28.0 / (15.0 * Math.PI);

    // Directional albedo of the single-scattering part (Fujii Oren-Nayar), closed form
    public static double FonAlbedo(double mu, double r)
    {
        mu = Math.Max(mu, 1e-6);
        double AF = 1.0 / (1.0 + FonC1 * r);
        double Si = Math.Sqrt(Math.Max(1.0 - mu * mu, 0.0));
        double G = Si * (Math.Acos(Math.Min(mu, 1.0)) - Si * mu) + (2.0 / 3.0) * ((Si / mu) * (1.0 - Si * Si * Si) - Si);
        return AF + (r * AF / Math.PI) * G;
    }

    // f_EON with albedo 1 (single scattering + multiple-scattering compensation)
    public static double EonWhite(double vx, double vy, double vz, double lx, double ly, double lz, double r)
    {
        if (r <= 0.0) return 1.0 / Math.PI;
        double muI = lz, muO = vz;
        double s = (lx * vx + ly * vy + lz * vz) - muI * muO;
        double sOverT = s > 0.0 ? s / Math.Max(muI, muO) : s;
        double AF = 1.0 / (1.0 + FonC1 * r);
        double fss = AF * (1.0 + r * sOverT) / Math.PI;
        double avgEF = AF * (1.0 + FonC2 * r);
        const double eps = 1e-7;
        double fms = Math.Max(eps, 1.0 - FonAlbedo(muO, r)) * Math.Max(eps, 1.0 - FonAlbedo(muI, r)) / (Math.PI * Math.Max(eps, 1.0 - avgEF));
        return fss + fms;
    }

    // f_EON (albedo 1) integrated over the azimuth phi in [0, 2 pi], closed form (checked against direct integration):
    // s = sin(i) sin(o) cos(phi), and the integral of s/t is sin(i) sin(o) (2 / max(mu_i, mu_o) - 2).
    // Turns hemisphere integrals into exact 1D integrals over mu_i, accurate even at grazing angles.
    public static double EonAzimuthal(double muO, double muI, double r)
    {
        if (r <= 0.0) return 2.0;
        double AF = 1.0 / (1.0 + FonC1 * r);
        double sO = Math.Sqrt(Math.Max(1.0 - muO * muO, 0.0)), sI = Math.Sqrt(Math.Max(1.0 - muI * muI, 0.0));
        double ss = AF / Math.PI * (2.0 * Math.PI + r * sI * sO * (2.0 / Math.Max(Math.Max(muI, muO), 1e-12) - 2.0));
        double avgEF = AF * (1.0 + FonC2 * r);
        const double eps = 1e-7;
        double ms = 2.0 * Math.Max(eps, 1.0 - FonAlbedo(muO, r)) * Math.Max(eps, 1.0 - FonAlbedo(muI, r)) / Math.Max(eps, 1.0 - avgEF);
        return ss + ms;
    }

    // ------------------------------------------------------------------ tables
    // Table entry k is at cos(angle) = k / (TableSize - 1), entry 0 at MinMu.
    public static double TableMu(int k) { return Math.Max((double)k / (TableSize - 1), MinMu); }

    public static double TableLookup(double[] table, int offset, double mu)
    {
        double x = Math.Max(0.0, Math.Min(1.0, mu)) * (TableSize - 1);
        int i = Math.Min((int)x, TableSize - 2);
        double f = x - i;
        return table[offset + i] * (1.0 - f) + table[offset + i + 1] * f;
    }

    // 2 * integral E(mu) mu dmu over the table (cosine-weighted hemispherical average)
    public static double HemisphericalAverage(double[] table, int offset)
    {
        const int steps = 1024;
        double sum = 0.0;
        for (int i = 0; i < steps; i++)
        {
            double mu = (i + 0.5) / steps;
            sum += TableLookup(table, offset, mu) * mu;
        }
        return 2.0 * sum / steps;
    }
}

// Everything the shader needs for one dielectric, plus the validation numbers. Plain C#: testable outside Unity.
//   Specular: GGX + Fresnel(ior) + Kulla-Conty multiple-scattering compensation (Kulla & Conty 2017, "Revisiting
//             Physically Based Shading at Imageworks"): rough surfaces no longer lose the light that bounces between
//             microfacets. Es(mu) = its directional albedo.
//   Diffuse:  a body of albedo rho under the boundary. Light gets in with (1 - Es(mu_i)), scatters (EON shape), and gets out
//             with (1 - Es(mu_o)) / n^2. Light reflected back inside by the boundary (share fInt) scatters again:
//             rho / (1 - rho fInt) (the "plastic" layer model, e.g. Mitsuba's plastic / roughplastic, with Es for F).
//             At normal incidence this is the Saunderson correction used for paints and coatings.
//   Energy:   a white body (albedo 1) absorbs nothing, so all light must come back out at every angle. For a Lambert body the
//             coupling gives this exactly; for a rough (EON) body it was off by up to -1.8 % / +0.6 % (validation A4), so the
//             diffuse part is scaled by Cn(mu_o) Cn(mu_i), solved per material by symmetric Sinkhorn scaling (keeps
//             reciprocity). Result: white furnace 100 % within 0.01 % for every parameter value.
public class DielectricTables_LIGHTING_SIMULATION_0
{
    public const int AlbedoSamplesPerSide = 64;   // 64 x 64 stratified samples per table entry
    public const int NormGrid = 512;              // cos(angle) points used to solve the diffuse normalization

    public double[] E1 = new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize];   // single-scatter GGX albedo, F = 1
    public double[] Es = new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize];   // full specular albedo (Fresnel + multiple scattering)
    public double[] Cn = new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize];   // diffuse energy normalization (1 for a Lambert body)
    public double E1Avg, EsAvg, FresnelAvg, MsScale, FInt, InvEta2;
    public double Roughness, Ior, DiffuseRoughness;
    public bool Exact;

    public void Compute(double roughness, double ior, bool exact, bool multipleScattering, double diffuseRoughness)
    {
        Roughness = roughness; Ior = Math.Max(ior, 1.0001); Exact = exact; DiffuseRoughness = Math.Max(0.0, Math.Min(1.0, diffuseRoughness));
        int n = AlbedoSamplesPerSide;
        double[] ess = new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize];
        for (int k = 0; k < MaterialMath_LIGHTING_SIMULATION_0.TableSize; k++)
        {
            double mu = MaterialMath_LIGHTING_SIMULATION_0.TableMu(k);
            E1[k] = MaterialMath_LIGHTING_SIMULATION_0.SpecularAlbedo(mu, roughness, Ior, exact, false, n);
            ess[k] = MaterialMath_LIGHTING_SIMULATION_0.SpecularAlbedo(mu, roughness, Ior, exact, true, n);
        }
        E1Avg = MaterialMath_LIGHTING_SIMULATION_0.HemisphericalAverage(E1, 0);
        FresnelAvg = MaterialMath_LIGHTING_SIMULATION_0.FresnelAverage(Ior, exact);
        MsScale = multipleScattering ? FresnelAvg * FresnelAvg * E1Avg / (1.0 - FresnelAvg * (1.0 - E1Avg)) : 0.0;
        for (int k = 0; k < MaterialMath_LIGHTING_SIMULATION_0.TableSize; k++)
            Es[k] = ess[k] + MsScale * (1.0 - E1[k]);
        EsAvg = MaterialMath_LIGHTING_SIMULATION_0.HemisphericalAverage(Es, 0);
        InvEta2 = 1.0 / (Ior * Ior);
        FInt = 1.0 - (1.0 - EsAvg) * InvEta2;
        SolveNormalization();
    }

    // Cn so that a white body sends back exactly the light the boundary lets in, at every angle:
    // Cn(mu_o) * integral (1 - Es(mu_i)) Cn(mu_i) Ebar(mu_o, mu_i) mu_i dmu_i = 1 - EsAvg   (Ebar = EonAzimuthal).
    // Symmetric Sinkhorn scaling with a square-root step; converges in a few dozen iterations. Lambert body: Cn = 1.
    private void SolveNormalization()
    {
        int T = MaterialMath_LIGHTING_SIMULATION_0.TableSize;
        if (DiffuseRoughness <= 0.0)
        {
            for (int k = 0; k < T; k++) Cn[k] = 1.0;
            return;
        }
        int N = NormGrid;
        double[] mu = new double[N], w = new double[N], c = new double[N], cNew = new double[N];
        double b = 0.0;
        for (int k = 0; k < N; k++)
        {
            mu[k] = (k + 0.5) / N;
            w[k] = (1.0 - SpecularAlbedoAt(mu[k])) * mu[k] / N;
            c[k] = 1.0;
            b += 2.0 * w[k];   // = 1 - EsAvg on this grid (what a Lambert body gives with c = 1)
        }
        double[] A = new double[N * N];
        for (int j = 0; j < N; j++)
            for (int k = j; k < N; k++)
            {
                double a = MaterialMath_LIGHTING_SIMULATION_0.EonAzimuthal(mu[j], mu[k], DiffuseRoughness);
                A[j * N + k] = a;
                A[k * N + j] = a;
            }
        for (int it = 0; it < 200; it++)
        {
            double resid = 0.0;
            for (int j = 0; j < N; j++)
            {
                double s = 0.0;
                for (int k = 0; k < N; k++) s += A[j * N + k] * w[k] * c[k];
                resid = Math.Max(resid, Math.Abs(c[j] * s / b - 1.0));
                cNew[j] = Math.Sqrt(c[j] * b / s);
            }
            double[] swap = c; c = cNew; cNew = swap;
            if (resid < 1e-12) break;
        }
        for (int k = 0; k < T; k++)
        {
            double x = MaterialMath_LIGHTING_SIMULATION_0.TableMu(k) * N - 0.5;
            if (x <= 0.0) Cn[k] = c[0];
            else if (x >= N - 1) Cn[k] = c[N - 1];
            else { int i = (int)x; double f = x - i; Cn[k] = c[i] * (1.0 - f) + c[i + 1] * f; }
        }
    }

    public double SpecularAlbedoAt(double mu) { return MaterialMath_LIGHTING_SIMULATION_0.TableLookup(Es, 0, mu); }
    public double NormalizationAt(double mu) { return MaterialMath_LIGHTING_SIMULATION_0.TableLookup(Cn, 0, mu); }

    // Multiplier of the diffuse part for body albedo rho: light reflected back inside by the boundary scatters again.
    public double BodyFactor(double rho) { return rho / Math.Max(1.0 - rho * FInt, 1e-6); }

    // The BRDF, C# twin of LS_EvalDielectric in Material_LIGHTING_SIMULATION_0.hlsl (used as the reference by the validation).
    // Local frame, z = normal; v toward the viewer, l toward the light. f(v, l) per channel = spec + BodyFactor(rho) * diffuseShape.
    public void Eval(double vx, double vy, double vz, double lx, double ly, double lz, out double spec, out double diffuseShape)
    {
        spec = 0.0;
        diffuseShape = 0.0;
        if (vz <= 0.0 || lz <= 0.0) return;
        double alpha = MaterialMath_LIGHTING_SIMULATION_0.Alpha(Roughness), a2 = alpha * alpha;
        double hx = vx + lx, hy = vy + ly, hz = vz + lz;
        double hl = Math.Sqrt(hx * hx + hy * hy + hz * hz);
        hx /= hl; hy /= hl; hz /= hl;
        double F = MaterialMath_LIGHTING_SIMULATION_0.Fresnel(vx * hx + vy * hy + vz * hz, Ior, Exact);
        double d = hz * hz * (a2 - 1.0) + 1.0;
        double D = a2 / (Math.PI * d * d);
        double G = 1.0 / (1.0 + MaterialMath_LIGHTING_SIMULATION_0.GgxLambda(vz, a2) + MaterialMath_LIGHTING_SIMULATION_0.GgxLambda(lz, a2));
        spec = F * D * G / (4.0 * vz * lz);
        if (MsScale > 0.0)
            spec += MsScale * (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(E1, 0, vz)) * (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(E1, 0, lz))
                    / (Math.PI * Math.Max(1.0 - E1Avg, 1e-6));
        diffuseShape = InvEta2 * (1.0 - SpecularAlbedoAt(vz)) * (1.0 - SpecularAlbedoAt(lz)) * NormalizationAt(vz) * NormalizationAt(lz)
                       * MaterialMath_LIGHTING_SIMULATION_0.EonWhite(vx, vy, vz, lx, ly, lz, DiffuseRoughness);
    }

    // Shape of the diffuse light leaving toward the viewer at cosine muO, for body albedo 1, before rho / (1 - rho fInt):
    // W(muO) = (1 / n^2) Cn(muO) * integral (1 - Es(mu_i)) Cn(mu_i) f_EON(v, l) cos(l) dl, as an exact 1D integral over mu_i
    // (the azimuth is integrated in closed form). With the normalization W = 1 - fInt at every angle, as for a Lambert body.
    public double DiffuseShape(double muO)
    {
        muO = Math.Max(muO, MaterialMath_LIGHTING_SIMULATION_0.MinMu);
        const int n = 2048;
        double sum = 0.0;
        for (int k = 0; k < n; k++)
        {
            double mi = (k + 0.5) / n;
            sum += (1.0 - SpecularAlbedoAt(mi)) * NormalizationAt(mi) * MaterialMath_LIGHTING_SIMULATION_0.EonAzimuthal(muO, mi, DiffuseRoughness) * mi;
        }
        return InvEta2 * NormalizationAt(muO) * sum / n;
    }

    // Diffuse reflectance (specular part excluded) toward a viewer at cosine muO, for body albedo rho
    public double DiffuseAlbedo(double muO, double rho)
    {
        double multi = rho / (1.0 - rho * FInt);
        return (1.0 - SpecularAlbedoAt(muO)) * multi * DiffuseShape(muO);
    }

    // Body albedo that gives the observed diffuse reflectance R for light arriving straight on (by reciprocity: viewer
    // straight on). Returns -1 when R is higher than this boundary allows even with rho = 1.
    public double SolveBodyAlbedo(double observed, out double maxObserved)
    {
        double k1 = (1.0 - SpecularAlbedoAt(1.0)) * DiffuseShape(1.0);   // observed = k1 * rho / (1 - rho fInt)
        maxObserved = k1 / (1.0 - FInt);
        if (observed <= 0.0) return 0.0;
        if (observed > maxObserved) return -1.0;
        double k = observed / k1;
        return Math.Min(k / (1.0 + k * FInt), 1.0);
    }
}

// Everything the shader needs for one CONDUCTOR (metal), plus the validation numbers. Plain C#: testable outside Unity.
//   Free electrons absorb the light that enters a metal within nanometres: there is no diffuse part. All reflection
//   happens at the surface, with the exact conductor Fresnel equations of the complex index n + i k per color channel
//   (so reflections carry the metal's tint and are already strong at normal incidence), spread by GGX microfacets.
//   Kulla-Conty multiple scattering per channel: Fms = Favg^2 E1avg / (1 - Favg (1 - E1avg)). With F = 1 a rough metal
//   then keeps all the light (white furnace 100 %); with the real F the rest is absorbed by the metal.
public class ConductorTables_LIGHTING_SIMULATION_0
{
    public const int AlbedoSamplesPerSide = 64;

    public double[] E1 = new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize];      // single-scatter GGX albedo, F = 1
    public double[][] Es = { new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize], new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize], new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize] };   // total reflectance per channel
    public double[] EsLuminance = new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize];   // for the data view
    public double[] N = new double[3], K = new double[3], F0 = new double[3], FresnelAvg = new double[3], MsColor = new double[3];
    public double E1Avg, Roughness;

    public void Compute(double roughness, double[] n, double[] k, bool multipleScattering)
    {
        Roughness = roughness;
        int T = MaterialMath_LIGHTING_SIMULATION_0.TableSize;
        for (int c = 0; c < 3; c++)
        {
            N[c] = Math.Max(n[c], 1e-4);
            K[c] = Math.Max(k[c], 0.0);
            F0[c] = MaterialMath_LIGHTING_SIMULATION_0.F0Conductor(N[c], K[c]);
            FresnelAvg[c] = MaterialMath_LIGHTING_SIMULATION_0.FresnelConductorAverage(N[c], K[c]);
        }
        var ess = new double[3][];
        for (int c = 0; c < 3; c++) ess[c] = new double[T];
        var tmp = new double[3];
        for (int i = 0; i < T; i++)
        {
            double mu = MaterialMath_LIGHTING_SIMULATION_0.TableMu(i);
            E1[i] = MaterialMath_LIGHTING_SIMULATION_0.SpecularAlbedo(mu, roughness, 1.5, true, false, AlbedoSamplesPerSide);
            MaterialMath_LIGHTING_SIMULATION_0.SpecularAlbedoConductor(mu, roughness, N, K, AlbedoSamplesPerSide, tmp);
            for (int c = 0; c < 3; c++) ess[c][i] = tmp[c];
        }
        E1Avg = MaterialMath_LIGHTING_SIMULATION_0.HemisphericalAverage(E1, 0);
        for (int c = 0; c < 3; c++)
        {
            double fa = FresnelAvg[c];
            MsColor[c] = multipleScattering ? fa * fa * E1Avg / (1.0 - fa * (1.0 - E1Avg)) : 0.0;
            for (int i = 0; i < T; i++) Es[c][i] = ess[c][i] + MsColor[c] * (1.0 - E1[i]);
        }
        for (int i = 0; i < T; i++) EsLuminance[i] = 0.2126 * Es[0][i] + 0.7152 * Es[1][i] + 0.0722 * Es[2][i];
    }

    // Total reflectance of channel c toward a viewer at cosine mu (the rest is absorbed by the metal)
    public double ReflectanceAt(int c, double mu) { return MaterialMath_LIGHTING_SIMULATION_0.TableLookup(Es[c], 0, mu); }

    // Reflectance with F = 1 (white furnace): single scattering + multiple scattering, should be 1
    public double WhiteFurnaceAt(double mu)
    {
        double e1 = MaterialMath_LIGHTING_SIMULATION_0.TableLookup(E1, 0, mu);
        return e1 + (MsColor[0] > 0.0 || MsColor[1] > 0.0 || MsColor[2] > 0.0 ? 1.0 - e1 : 0.0);
    }

    // The BRDF per channel, C# twin of LS_EvalConductor. white = F 1 (furnace test).
    public void Eval(double vx, double vy, double vz, double lx, double ly, double lz, bool white, double[] f)
    {
        f[0] = 0.0; f[1] = 0.0; f[2] = 0.0;
        if (vz <= 0.0 || lz <= 0.0) return;
        double alpha = MaterialMath_LIGHTING_SIMULATION_0.Alpha(Roughness), a2 = alpha * alpha;
        double hx = vx + lx, hy = vy + ly, hz = vz + lz;
        double hl = Math.Sqrt(hx * hx + hy * hy + hz * hz);
        hx /= hl; hy /= hl; hz /= hl;
        double voh = vx * hx + vy * hy + vz * hz;
        double d = hz * hz * (a2 - 1.0) + 1.0;
        double D = a2 / (Math.PI * d * d);
        double G = 1.0 / (1.0 + MaterialMath_LIGHTING_SIMULATION_0.GgxLambda(vz, a2) + MaterialMath_LIGHTING_SIMULATION_0.GgxLambda(lz, a2));
        double common = D * G / (4.0 * vz * lz);
        double msShape = (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(E1, 0, vz)) * (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(E1, 0, lz))
                         / (Math.PI * Math.Max(1.0 - E1Avg, 1e-6));
        bool ms = MsColor[0] > 0.0 || MsColor[1] > 0.0 || MsColor[2] > 0.0;
        for (int c = 0; c < 3; c++)
        {
            double F = white ? 1.0 : MaterialMath_LIGHTING_SIMULATION_0.FresnelConductor(voh, N[c], K[c]);
            f[c] = F * common + (ms ? (white ? 1.0 : MsColor[c]) * msShape : 0.0);
        }
    }
}
