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

// ------------------------------------------------------------------ clearcoat (capability)
// The base under a clear coat, as the coat model needs it. "White" = the furnace version (body albedo 1, metal F = 1).
public interface ICoatBase_LIGHTING_SIMULATION_0
{
    double Roughness { get; }
    // f(v, l) per color, without the cosine. Local frame, z = normal.
    void Eval(double vx, double vy, double vz, double lx, double ly, double lz, bool white, double[] f);
    // How the base's reflection of light from a direction at cosine muV spreads over r.Length equal bins of cos(angle):
    // the reflected light per bin, per color (each row sums to the base's albedo at muV).
    void KernelRows(double muV, bool white, double[] r, double[] g, double[] b);
    // Cosine-weighted hemispherical average of the total reflectance, per color (real colors)
    void AverageAlbedo(double[] rgb);
    // One step of a random walk on the base (validation references): for light arriving from v, draws the reflected
    // direction l lobe by lobe (each lobe in proportion to its strength) and returns the weight per color, about 1 at most.
    bool SampleWalk(double vx, double vy, double vz, double u0, double u1, double u2, out double lx, out double ly, out double lz, double[] w);
}

public static class CoatKernel_LIGHTING_SIMULATION_0
{
    public const int Grid = 64;   // 64 x 64 visible-normal samples per row

    // Single-scatter GGX reflection per bin of cos(l), per color: each visible-normal sample weighs F(v.h) G2 / G1
    // (same packed grid as MaterialMath.SpecularAlbedo). fresnel(voh, F) writes F per color.
    public static void Ggx(double muV, double roughness, Action<double, double[]> fresnel, double[] r, double[] g, double[] b)
    {
        muV = Math.Max(muV, MaterialMath_LIGHTING_SIMULATION_0.MinMu);
        double vx = Math.Sqrt(1.0 - muV * muV), vz = muV;
        double alpha = MaterialMath_LIGHTING_SIMULATION_0.Alpha(roughness), a2 = alpha * alpha;
        double lv = MaterialMath_LIGHTING_SIMULATION_0.GgxLambda(vz, a2);
        int bins = r.Length, n = Grid;
        var F = new double[3];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double ti = (i + 0.5) / n, tw = 2.0 * (1.0 - ti);
                double hx, hy, hz;
                MaterialMath_LIGHTING_SIMULATION_0.SampleGgxVndf(vx, 0.0, vz, alpha, 1.0 - (1.0 - ti) * (1.0 - ti), (j + 0.5) / n, out hx, out hy, out hz);
                double voh = vx * hx + vz * hz;
                double lz = 2.0 * voh * hz - vz;
                if (lz <= 0.0) continue;
                int k = Math.Min((int)(lz * bins), bins - 1);
                double w = tw * (1.0 + lv) / (1.0 + lv + MaterialMath_LIGHTING_SIMULATION_0.GgxLambda(lz, a2)) / (n * n);
                fresnel(voh, F);
                r[k] += w * F[0];
                g[k] += w * F[1];
                b[k] += w * F[2];
            }
    }

    // out[b] = integral of fn(mu) over bin b (16 points per bin)
    public static void Binned(Func<double, double> fn, double[] result)
    {
        int bins = result.Length;
        const int sub = 16;
        for (int k = 0; k < bins; k++)
        {
            double s = 0.0;
            for (int i = 0; i < sub; i++) s += fn((k + (i + 0.5) / sub) / bins);
            result[k] = s / (sub * bins);
        }
    }

    public static void Clear(double[] r, double[] g, double[] b)
    {
        Array.Clear(r, 0, r.Length);
        Array.Clear(g, 0, g.Length);
        Array.Clear(b, 0, b.Length);
    }

    // Visible-normal reflection: l for v, and G2 / G1 (the sample's weight with F = 1). False below the surface.
    public static bool VndfReflect(double vx, double vy, double vz, double roughness, double u1, double u2,
                                   out double lx, out double ly, out double lz, out double voh, out double g2OverG1)
    {
        double alpha = MaterialMath_LIGHTING_SIMULATION_0.Alpha(roughness), a2 = alpha * alpha;
        double hx, hy, hz;
        MaterialMath_LIGHTING_SIMULATION_0.SampleGgxVndf(vx, vy, vz, alpha, u1, u2, out hx, out hy, out hz);
        voh = vx * hx + vy * hy + vz * hz;
        lx = 2.0 * voh * hx - vx;
        ly = 2.0 * voh * hy - vy;
        lz = 2.0 * voh * hz - vz;
        double lv = MaterialMath_LIGHTING_SIMULATION_0.GgxLambda(vz, a2);
        g2OverG1 = lz > 0.0 ? (1.0 + lv) / (1.0 + lv + MaterialMath_LIGHTING_SIMULATION_0.GgxLambda(lz, a2)) : 0.0;
        return lz > 0.0;
    }

    // Cumulative table of (1 - E1(mu)) mu over [0, 1] (the multiple-scattering lobe's cos(angle) density), for sampling it
    public static double[] MsCdf(double[] e1)
    {
        const int n = 512;
        var cdf = new double[n + 1];
        for (int i = 0; i < n; i++)
        {
            double mu = (i + 0.5) / n;
            cdf[i + 1] = cdf[i] + (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(e1, 0, mu)) * mu / n;
        }
        for (int i = 1; i <= n; i++) cdf[i] /= Math.Max(cdf[n], 1e-300);
        return cdf;
    }

    // Draws cos(angle) from that density, azimuth uniform
    public static void SampleMs(double[] cdf, double u1, double u2, out double lx, out double ly, out double lz)
    {
        int n = cdf.Length - 1, lo = 0, hi = n;
        while (hi - lo > 1) { int m = (lo + hi) / 2; if (cdf[m] <= u1) lo = m; else hi = m; }
        double span = cdf[lo + 1] - cdf[lo];
        double mu = (lo + (span > 0.0 ? (u1 - cdf[lo]) / span : 0.5)) / n;
        double s = Math.Sqrt(Math.Max(1.0 - mu * mu, 0.0)), ph = 2.0 * Math.PI * u2;
        lx = s * Math.Cos(ph);
        ly = s * Math.Sin(ph);
        lz = mu;
    }
}

// A dielectric base (GGX highlight + Kulla-Conty + body under its boundary) under a coat
public class DielectricCoatBase_LIGHTING_SIMULATION_0 : ICoatBase_LIGHTING_SIMULATION_0
{
    public readonly DielectricTables_LIGHTING_SIMULATION_0 T;
    public readonly double[] Rho;   // body albedo per color

    public DielectricCoatBase_LIGHTING_SIMULATION_0(DielectricTables_LIGHTING_SIMULATION_0 t, double r, double g, double b)
    {
        T = t;
        Rho = new double[] { r, g, b };
    }

    public double Roughness { get { return T.Roughness; } }

    public void Eval(double vx, double vy, double vz, double lx, double ly, double lz, bool white, double[] f)
    {
        double sp, df;
        T.Eval(vx, vy, vz, lx, ly, lz, out sp, out df);
        for (int c = 0; c < 3; c++) f[c] = sp + T.BodyFactor(white ? 1.0 : Rho[c]) * df;
    }

    public void KernelRows(double muV, bool white, double[] r, double[] g, double[] b)
    {
        CoatKernel_LIGHTING_SIMULATION_0.Clear(r, g, b);
        DielectricTables_LIGHTING_SIMULATION_0 t = T;
        CoatKernel_LIGHTING_SIMULATION_0.Ggx(muV, t.Roughness, (voh, F) =>
        {
            double f = MaterialMath_LIGHTING_SIMULATION_0.Fresnel(voh, t.Ior, t.Exact);
            F[0] = f; F[1] = f; F[2] = f;
        }, r, g, b);
        int bins = r.Length;
        var tmp = new double[bins];
        if (t.MsScale > 0.0)
        {
            double k = t.MsScale * (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(t.E1, 0, muV)) / Math.Max(1.0 - t.E1Avg, 1e-6);
            CoatKernel_LIGHTING_SIMULATION_0.Binned(mu => (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(t.E1, 0, mu)) * 2.0 * mu, tmp);
            for (int i = 0; i < bins; i++) { r[i] += k * tmp[i]; g[i] += k * tmp[i]; b[i] += k * tmp[i]; }
        }
        double shape = t.InvEta2 * (1.0 - t.SpecularAlbedoAt(muV)) * t.NormalizationAt(muV);
        double dr = t.DiffuseRoughness;
        CoatKernel_LIGHTING_SIMULATION_0.Binned(mu => (1.0 - t.SpecularAlbedoAt(mu)) * t.NormalizationAt(mu) * MaterialMath_LIGHTING_SIMULATION_0.EonAzimuthal(muV, mu, dr) * mu, tmp);
        double kr = shape * t.BodyFactor(white ? 1.0 : Rho[0]), kg = shape * t.BodyFactor(white ? 1.0 : Rho[1]), kb = shape * t.BodyFactor(white ? 1.0 : Rho[2]);
        for (int i = 0; i < bins; i++) { r[i] += kr * tmp[i]; g[i] += kg * tmp[i]; b[i] += kb * tmp[i]; }
    }

    public void AverageAlbedo(double[] rgb)
    {
        const int n = 64;
        double spec = 0.0, diff = 0.0;
        for (int i = 0; i < n; i++)
        {
            double mu = (i + 0.5) / n;
            double es = T.SpecularAlbedoAt(mu);
            spec += es * 2.0 * mu / n;
            diff += (1.0 - es) * T.DiffuseShape(mu) * 2.0 * mu / n;
        }
        for (int c = 0; c < 3; c++) rgb[c] = spec + T.BodyFactor(Rho[c]) * diff;
    }

    private double[] _msCdf;

    // Lobes: the highlight (visible normals, Fresnel), Kulla-Conty (its own density), the body (cosine-weighted)
    public bool SampleWalk(double vx, double vy, double vz, double u0, double u1, double u2, out double lx, out double ly, out double lz, double[] w)
    {
        const double pSpec = 0.15;
        double pMs = T.MsScale > 0.0 ? 0.05 : 0.0, pBody = 1.0 - pSpec - pMs;
        w[0] = 0.0; w[1] = 0.0; w[2] = 0.0;
        if (u0 < pSpec)
        {
            double voh, g;
            if (!CoatKernel_LIGHTING_SIMULATION_0.VndfReflect(vx, vy, vz, T.Roughness, u1, u2, out lx, out ly, out lz, out voh, out g)) return false;
            double f = MaterialMath_LIGHTING_SIMULATION_0.Fresnel(voh, T.Ior, T.Exact) * g / pSpec;
            w[0] = f; w[1] = f; w[2] = f;
            return true;
        }
        if (u0 < pSpec + pMs)
        {
            if (_msCdf == null) _msCdf = CoatKernel_LIGHTING_SIMULATION_0.MsCdf(T.E1);
            CoatKernel_LIGHTING_SIMULATION_0.SampleMs(_msCdf, u1, u2, out lx, out ly, out lz);
            double f = T.MsScale * (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(T.E1, 0, vz)) / pMs;
            w[0] = f; w[1] = f; w[2] = f;
            return lz > 0.0;
        }
        double r = Math.Sqrt(u1), ph = 2.0 * Math.PI * u2;
        lx = r * Math.Cos(ph);
        ly = r * Math.Sin(ph);
        lz = Math.Sqrt(Math.Max(1.0 - u1, 0.0));
        if (lz <= 0.0) return false;
        double sp, df;
        T.Eval(vx, vy, vz, lx, ly, lz, out sp, out df);
        for (int c = 0; c < 3; c++) w[c] = Math.PI * T.BodyFactor(Rho[c]) * df / pBody;
        return true;
    }
}

// A metal base (GGX + per-color Kulla-Conty) under a coat
public class ConductorCoatBase_LIGHTING_SIMULATION_0 : ICoatBase_LIGHTING_SIMULATION_0
{
    public readonly ConductorTables_LIGHTING_SIMULATION_0 T;

    public ConductorCoatBase_LIGHTING_SIMULATION_0(ConductorTables_LIGHTING_SIMULATION_0 t) { T = t; }

    public double Roughness { get { return T.Roughness; } }

    public void Eval(double vx, double vy, double vz, double lx, double ly, double lz, bool white, double[] f)
    {
        T.Eval(vx, vy, vz, lx, ly, lz, white, f);
    }

    public void KernelRows(double muV, bool white, double[] r, double[] g, double[] b)
    {
        CoatKernel_LIGHTING_SIMULATION_0.Clear(r, g, b);
        ConductorTables_LIGHTING_SIMULATION_0 t = T;
        CoatKernel_LIGHTING_SIMULATION_0.Ggx(muV, t.Roughness, (voh, F) =>
        {
            for (int c = 0; c < 3; c++) F[c] = white ? 1.0 : MaterialMath_LIGHTING_SIMULATION_0.FresnelConductor(voh, t.N[c], t.K[c]);
        }, r, g, b);
        if (t.MsColor[0] > 0.0 || t.MsColor[1] > 0.0 || t.MsColor[2] > 0.0)
        {
            int bins = r.Length;
            var tmp = new double[bins];
            double k = (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(t.E1, 0, muV)) / Math.Max(1.0 - t.E1Avg, 1e-6);
            CoatKernel_LIGHTING_SIMULATION_0.Binned(mu => (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(t.E1, 0, mu)) * 2.0 * mu, tmp);
            double kr = k * (white ? 1.0 : t.MsColor[0]), kg = k * (white ? 1.0 : t.MsColor[1]), kb = k * (white ? 1.0 : t.MsColor[2]);
            for (int i = 0; i < bins; i++) { r[i] += kr * tmp[i]; g[i] += kg * tmp[i]; b[i] += kb * tmp[i]; }
        }
    }

    public void AverageAlbedo(double[] rgb)
    {
        for (int c = 0; c < 3; c++) rgb[c] = MaterialMath_LIGHTING_SIMULATION_0.HemisphericalAverage(T.Es[c], 0);
    }

    private double[] _msCdf;

    // Lobes: the highlight with chance E1(v) (weight F G2 / G1 / E1), Kulla-Conty with the rest (weight: its color)
    public bool SampleWalk(double vx, double vy, double vz, double u0, double u1, double u2, out double lx, out double ly, out double lz, double[] w)
    {
        bool ms = T.MsColor[0] > 0.0 || T.MsColor[1] > 0.0 || T.MsColor[2] > 0.0;
        double e1v = MaterialMath_LIGHTING_SIMULATION_0.TableLookup(T.E1, 0, vz);
        double pSpec = ms ? Math.Max(Math.Min(e1v, 0.995), 0.005) : 1.0;
        w[0] = 0.0; w[1] = 0.0; w[2] = 0.0;
        if (u0 < pSpec)
        {
            double voh, g;
            if (!CoatKernel_LIGHTING_SIMULATION_0.VndfReflect(vx, vy, vz, T.Roughness, u1, u2, out lx, out ly, out lz, out voh, out g)) return false;
            for (int c = 0; c < 3; c++) w[c] = MaterialMath_LIGHTING_SIMULATION_0.FresnelConductor(voh, T.N[c], T.K[c]) * g / pSpec;
            return true;
        }
        if (_msCdf == null) _msCdf = CoatKernel_LIGHTING_SIMULATION_0.MsCdf(T.E1);
        CoatKernel_LIGHTING_SIMULATION_0.SampleMs(_msCdf, u1, u2, out lx, out ly, out lz);
        for (int c = 0; c < 3; c++) w[c] = T.MsColor[c] * (1.0 - e1v) / (1.0 - pSpec);
        return lz > 0.0;
    }
}

// Clear coat over a base: everything the GPU needs for one coated material, plus the C# twin of LS_EvalCoated.
//   Coat: a smooth or rough dielectric interface (GGX + exact Fresnel + Kulla-Conty) of index n: its highlight is the
//     dielectric's highlight with the coat's values. Es(mu) = its directional albedo.
//   Base: light gets through the coat with (1 - Es(mu_l)), is reflected by the base (computed with the coat's index as its
//     outside: Under), gets out with (1 - Es(mu_v)) / n^2, tinted by T = exp(-tau (1/mu_v' + 1/mu_l')) along the path
//     inside the coat (mu' = cosines after refraction).
//   Energy, per color: C(mu_v) C(mu_l) on the base part makes the model reflect, at every angle, exactly what the real
//     layered system does. That target comes from the adding method (on cos(angle) bins inside a smooth coat: light enters,
//     is tinted, reflected by the base, tinted, and leaves or is reflected back by the coat - total internal reflection
//     included - again and again, summed exactly by one linear solve). It matters for shiny bases: their light bounces
//     between coat and base at the same angle, which no single factor can describe. C is solved by the square-root
//     Sinkhorn step of the dielectric's Cn. With a white base (furnace test) the target is all the light: CWhite, MultiWhite.
//   Weight w: share of the surface with the coat; the rest is the plain base (Air).
//   Not modeled: the base's highlight is not reshaped by refraction into the coat (its energy per angle is exact).
public class CoatModel_LIGHTING_SIMULATION_0
{
    public const int Bins = 128;   // cos(angle) bins of the energy solves

    public readonly DielectricTables_LIGHTING_SIMULATION_0 Coat = new DielectricTables_LIGHTING_SIMULATION_0();
    public ICoatBase_LIGHTING_SIMULATION_0 Under, Air;
    public double Weight, Ior, MultiWhite, BaseLuminance, MaxResidual, CMin, CMax;
    public readonly double[] Tau = new double[3], BaseAverage = new double[3];
    public readonly double[] CWhite = new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize];   // white base: coupling at the table points
    public readonly double[][] CColor = { new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize], new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize],
                                          new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize] };   // real colors, per color
    public readonly double[][] ExactAlbedo = { new double[Bins], new double[Bins], new double[Bins] };   // adding method, at the bin centers (air side)

    public void Compute(double weight, double ior, double roughness, double[] tint, ICoatBase_LIGHTING_SIMULATION_0 under, ICoatBase_LIGHTING_SIMULATION_0 air)
    {
        Weight = Math.Max(0.0, Math.Min(1.0, weight));
        Ior = Math.Max(ior, 1.0001);
        Under = under;
        Air = air;
        Coat.Compute(roughness, Ior, true, true, 0.0);
        MultiWhite = 1.0 / Math.Max(1.0 - Coat.FInt, 1e-6);
        under.AverageAlbedo(BaseAverage);
        for (int c = 0; c < 3; c++) Tau[c] = -Math.Log(Math.Max(Math.Min(tint[c], 1.0), 1e-6)) / 2.0;
        BaseLuminance = 0.2126 * BaseAverage[0] + 0.7152 * BaseAverage[1] + 0.0722 * BaseAverage[2];
        SolveWhite();
        SolveColors();
    }

    // Cosine inside the coat for an outside direction at cosine mu (Snell's law); same as LS_CoatCos
    public double CoatCos(double mu) { return Math.Sqrt(Math.Max(1.0 - (1.0 - mu * mu) / (Ior * Ior), 0.0)); }

    public double CoatAlbedoAt(double mu) { return Coat.SpecularAlbedoAt(mu); }
    public double CouplingWhiteAt(double mu) { return MaterialMath_LIGHTING_SIMULATION_0.TableLookup(CWhite, 0, mu); }
    public double CouplingAt(int c, double mu) { return MaterialMath_LIGHTING_SIMULATION_0.TableLookup(CColor[c], 0, mu); }

    // Reflectance of the real layered system toward a viewer at cosine mu, per color (adding method, between bin centers)
    public double ExactAlbedoAt(int c, double mu)
    {
        double x = Math.Max(0.0, Math.Min(1.0, mu)) * Bins - 0.5;
        if (x <= 0.0) return ExactAlbedo[c][0];
        if (x >= Bins - 1) return ExactAlbedo[c][Bins - 1];
        int i = (int)x;
        double f = x - i;
        return ExactAlbedo[c][i] * (1.0 - f) + ExactAlbedo[c][i + 1] * f;
    }

    // White base: Es(mu) + (1 - Es(mu)) C(mu) (M / n^2) integral f_white(v, l) (1 - Es(l)) C(l) cos(l) dl = 1 at every angle.
    private void SolveWhite()
    {
        int N = Bins;
        var P = new double[N * N];
        var rr = new double[N];
        var gg = new double[N];
        var bb = new double[N];
        var es = new double[N];
        var target = new double[N];
        for (int v = 0; v < N; v++)
        {
            double mu = (v + 0.5) / N;
            es[v] = Coat.SpecularAlbedoAt(mu);
            Under.KernelRows(mu, true, rr, gg, bb);
            Array.Copy(rr, 0, P, v * N, N);
            target[v] = 1.0 - es[v];
        }
        double[] x = Sinkhorn(P, target, MultiWhite * Coat.InvEta2);
        ToTable(x, es, null, CWhite);
        CMin = 1e30;
        CMax = -1e30;
        foreach (double cv in CWhite) { CMin = Math.Min(CMin, cv); CMax = Math.Max(CMax, cv); }
    }

    // Real colors: the exact layered reflectance by the adding method, then C per color so the model matches it
    private void SolveColors()
    {
        int N = Bins;
        double n = Ior;
        var mid = new double[N];
        for (int i = 0; i < N; i++) mid[i] = (i + 0.5) / N;

        // the base's reflection between bins of cos(angle). The same table serves twice: inside the coat for the adding
        // method (physical cosines), and at the outside cosines where the model evaluates the base.
        var Kin = new double[3][];
        for (int c = 0; c < 3; c++) Kin[c] = new double[N * N];
        var r = new double[N];
        var g = new double[N];
        var b = new double[N];
        for (int i = 0; i < N; i++)
        {
            Under.KernelRows(mid[i], false, r, g, b);
            Array.Copy(r, 0, Kin[0], i * N, N);
            Array.Copy(g, 0, Kin[1], i * N, N);
            Array.Copy(b, 0, Kin[2], i * N, N);
        }
        double[][] Kair = Kin;
        // the coat seen from inside: transmitted out (1 - F) or reflected back (F, total beyond the critical angle).
        // Averaged over each bin (cosine-weighted, 32 points): F jumps steeply at the critical angle, inside one bin.
        var tOut = new double[N];
        for (int j = 0; j < N; j++)
        {
            double s = 0.0, wsum = 0.0;
            for (int q = 0; q < 32; q++)
            {
                double mu = (j + (q + 0.5) / 32.0) / N;
                s += (1.0 - MaterialMath_LIGHTING_SIMULATION_0.FresnelExact(mu, 1.0 / n)) * mu;
                wsum += mu;
            }
            tOut[j] = s / wsum;
        }

        var es = new double[N];
        for (int v = 0; v < N; v++) es[v] = Coat.SpecularAlbedoAt(mid[v]);
        var rows = new double[3][];
        for (int c = 0; c < 3; c++) rows[c] = new double[N];

        for (int c = 0; c < 3; c++)
        {
            // y = (I - M)^-1 t, M[i][j] = r_i e_i K[i][j] e_j: what finally leaves, for light just reflected up by the base
            var e = new double[N];
            for (int j = 0; j < N; j++) e[j] = Math.Exp(-Tau[c] / mid[j]);
            var A = new double[N * N];
            for (int i = 0; i < N; i++)
                for (int j = 0; j < N; j++)
                    A[i * N + j] = (i == j ? 1.0 : 0.0) - (1.0 - tOut[i]) * e[i] * Kin[c][i * N + j] * e[j];
            double[] y = Solve(A, tOut, N);

            // light from outside at the bin cosines: enters at the refracted cosine, tinted down, reflected by the base
            var target = new double[N];
            var eAir = new double[N];
            for (int v = 0; v < N; v++)
            {
                double muT = CoatCos(mid[v]);
                double F = MaterialMath_LIGHTING_SIMULATION_0.FresnelExact(mid[v], n);
                Under.KernelRows(muT, false, rows[0], rows[1], rows[2]);
                double down = Math.Exp(-Tau[c] / Math.Max(muT, 1e-4));
                double sum = 0.0;
                for (int j = 0; j < N; j++) sum += rows[c][j] * e[j] * y[j];
                double exact = F + (1.0 - F) * down * sum;
                ExactAlbedo[c][v] = exact;
                target[v] = Math.Max(exact - es[v], 0.0);
                eAir[v] = down;   // the model's tint for this outside direction: one pass at the refracted cosine
            }
            // model: (1/n^2) x_v (P x)_v = target_v with x = (1 - Es) C e (M folded into C)
            double[] x = Sinkhorn(Kair[c], target, Coat.InvEta2);
            ToTable(x, es, eAir, CColor[c]);
        }
    }

    // x_v a (P x)_v = target_v by square-root Sinkhorn steps (as the dielectric's Cn). Starts from x = target.
    private double[] Sinkhorn(double[] P, double[] target, double a)
    {
        int N = target.Length;
        var x = new double[N];
        var xn = new double[N];
        for (int v = 0; v < N; v++) x[v] = Math.Max(target[v], 1e-12);
        MaxResidual = 0.0;
        double resid = 1.0;
        for (int it = 0; it < 2000 && resid > 1e-10; it++)
        {
            resid = 0.0;
            for (int v = 0; v < N; v++)
            {
                double s = 0.0;
                for (int j = 0; j < N; j++) s += P[v * N + j] * x[j];
                double t = target[v];
                if (t <= 1e-12 || s <= 1e-300) { xn[v] = t <= 1e-12 ? 0.0 : x[v]; continue; }
                resid = Math.Max(resid, Math.Abs(x[v] * a * s / t - 1.0));
                xn[v] = Math.Sqrt(x[v] * t / (a * s));
            }
            double[] sw = x; x = xn; xn = sw;
        }
        MaxResidual = Math.Max(MaxResidual, resid);
        return x;
    }

    // C = x / ((1 - Es) e) at the bin centers, then linear to the table points cos = k / 31 (nearest bin at the ends)
    private static void ToTable(double[] x, double[] es, double[] e, double[] table)
    {
        int N = x.Length;
        var cb = new double[N];
        for (int i = 0; i < N; i++) cb[i] = x[i] / Math.Max((1.0 - es[i]) * (e != null ? e[i] : 1.0), 1e-9);
        for (int k = 0; k < table.Length; k++)
        {
            double pos = MaterialMath_LIGHTING_SIMULATION_0.TableMu(k) * N - 0.5;
            if (pos <= 0.0) table[k] = cb[0];
            else if (pos >= N - 1) table[k] = cb[N - 1];
            else
            {
                int i = (int)pos;
                double f = pos - i;
                table[k] = cb[i] * (1.0 - f) + cb[i + 1] * f;
            }
        }
    }

    // Gaussian elimination with partial pivoting: A x = b (A is N x N, row-major; A and b are not kept)
    private static double[] Solve(double[] A, double[] b0, int N)
    {
        var b = (double[])b0.Clone();
        for (int col = 0; col < N; col++)
        {
            int piv = col;
            for (int row = col + 1; row < N; row++) if (Math.Abs(A[row * N + col]) > Math.Abs(A[piv * N + col])) piv = row;
            if (piv != col)
            {
                for (int k = 0; k < N; k++) { double t = A[col * N + k]; A[col * N + k] = A[piv * N + k]; A[piv * N + k] = t; }
                double tb = b[col]; b[col] = b[piv]; b[piv] = tb;
            }
            double d = A[col * N + col];
            for (int row = col + 1; row < N; row++)
            {
                double f = A[row * N + col] / d;
                if (f == 0.0) continue;
                for (int k = col; k < N; k++) A[row * N + k] -= f * A[col * N + k];
                b[row] -= f * b[col];
            }
        }
        var x = new double[N];
        for (int row = N - 1; row >= 0; row--)
        {
            double s = b[row];
            for (int k = row + 1; k < N; k++) s -= A[row * N + k] * x[k];
            x[row] = s / A[row * N + row];
        }
        return x;
    }

    // Total reflectance with a white base toward a viewer at cosine mu, with the table values the GPU uses
    public double WhiteAlbedoAt(double mu)
    {
        int N = Bins;
        var r = new double[N];
        var g = new double[N];
        var b = new double[N];
        Under.KernelRows(mu, true, r, g, b);
        double s = 0.0;
        for (int j = 0; j < N; j++)
        {
            double mj = (j + 0.5) / N;
            s += r[j] * (1.0 - CoatAlbedoAt(mj)) * CouplingWhiteAt(mj);
        }
        double es = CoatAlbedoAt(mu);
        double coated = es + MultiWhite * Coat.InvEta2 * (1.0 - es) * CouplingWhiteAt(mu) * s;
        return Weight * coated + (1.0 - Weight);   // the uncoated share of a white base keeps all the light
    }

    // The coated BRDF per color: C# twin of LS_EvalCoated
    public void Eval(double vx, double vy, double vz, double lx, double ly, double lz, bool white, double[] f)
    {
        f[0] = 0.0; f[1] = 0.0; f[2] = 0.0;
        if (vz <= 0.0 || lz <= 0.0) return;
        var tmp = new double[3];
        if (Weight < 1.0)
        {
            Air.Eval(vx, vy, vz, lx, ly, lz, white, tmp);
            for (int c = 0; c < 3; c++) f[c] = (1.0 - Weight) * tmp[c];
        }
        double sp, df;
        Coat.Eval(vx, vy, vz, lx, ly, lz, out sp, out df);   // sp = the coat's highlight
        double k = Coat.InvEta2 * (1.0 - CoatAlbedoAt(vz)) * (1.0 - CoatAlbedoAt(lz));
        Under.Eval(vx, vy, vz, lx, ly, lz, white, tmp);
        double pathInv = 1.0 / Math.Max(CoatCos(vz), 1e-4) + 1.0 / Math.Max(CoatCos(lz), 1e-4);
        for (int c = 0; c < 3; c++)
        {
            double cc = white ? CouplingWhiteAt(vz) * CouplingWhiteAt(lz) * MultiWhite : CouplingAt(c, vz) * CouplingAt(c, lz);
            double T = white ? 1.0 : Math.Exp(-Tau[c] * pathInv);
            f[c] += Weight * (sp + k * cc * T * tmp[c]);
        }
    }
}
