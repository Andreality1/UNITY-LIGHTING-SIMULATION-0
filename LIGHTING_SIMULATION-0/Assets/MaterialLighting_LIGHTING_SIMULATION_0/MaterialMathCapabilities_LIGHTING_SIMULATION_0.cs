using System;
using System.Collections.Generic;

// MaterialMathCapabilities_LIGHTING_SIMULATION_0: C# side of the capability formulas in Material_LIGHTING_SIMULATION_0.hlsl.
// Now: anisotropy of metals (brushed / lathe-turned grain) sheen (fibers over a non-metal: satin, velvet) and thin film (oil slick, soap bubble) and subsurface (skin). Plain C# 5, no Unity types.
// A change of a formula here must be made in the .hlsl too (and back).
//
// Local frame of a surface point: z = normal, x = along the grain, y = across the grain.

public static class AnisoMath_LIGHTING_SIMULATION_0
{
    // aspect = sqrt(1 - 0.9 amount) (Burley 2012). Roughness alpha along the grain = alpha x aspect, across it = alpha / aspect.
    // Their product stays alpha^2: amount changes the shape of the highlight, not the average roughness.
    public static double Aspect(double amount) { return Math.Sqrt(1.0 - 0.9 * Math.Max(0.0, Math.Min(1.0, amount))); }

    public static void AlphaXY(double roughness, double aspect, out double ax, out double ay)
    {
        double a = MaterialMath_LIGHTING_SIMULATION_0.Alpha(roughness);
        double lo = MaterialMath_LIGHTING_SIMULATION_0.MinRoughness * MaterialMath_LIGHTING_SIMULATION_0.MinRoughness;
        ax = Math.Max(a * aspect, lo);
        ay = Math.Max(a / aspect, lo);
    }

    // Smith shadowing term of a direction w (twin of LS_GGX_Lambda2)
    public static double Lambda(double wx, double wy, double wz, double ax, double ay)
    {
        double t = (ax * ax * wx * wx + ay * ay * wy * wy) / Math.Max(wz * wz, 1e-12);
        return 0.5 * (-1.0 + Math.Sqrt(1.0 + t));
    }

    // Visible-normal sampling with two roughness values (Heitz 2018), twin of LS_SampleGGXVNDF2
    public static void SampleVndf(double vx, double vy, double vz, double ax, double ay, double u1, double u2,
                                  out double hx, out double hy, out double hz)
    {
        double Vx = ax * vx, Vy = ay * vy, Vz = vz;
        double len = Math.Sqrt(Vx * Vx + Vy * Vy + Vz * Vz);
        Vx /= len; Vy /= len; Vz /= len;
        double lensq = Vx * Vx + Vy * Vy;
        double T1x = 1.0, T1y = 0.0;
        if (lensq > 0.0) { double il = 1.0 / Math.Sqrt(lensq); T1x = -Vy * il; T1y = Vx * il; }
        double T2x = -Vz * T1y, T2y = Vz * T1x, T2z = Vx * T1y - Vy * T1x;
        double r = Math.Sqrt(u1), phi = 2.0 * Math.PI * u2;
        double t1 = r * Math.Cos(phi), t2 = r * Math.Sin(phi);
        double s = 0.5 * (1.0 + Vz);
        t2 = (1.0 - s) * Math.Sqrt(Math.Max(1.0 - t1 * t1, 0.0)) + s * t2;
        double t3 = Math.Sqrt(Math.Max(1.0 - t1 * t1 - t2 * t2, 0.0));
        double nx = t1 * T1x + t2 * T2x + t3 * Vx;
        double ny = t1 * T1y + t2 * T2y + t3 * Vy;
        double nz = t2 * T2z + t3 * Vz;
        hx = ax * nx; hy = ay * ny; hz = Math.Max(nz, 1e-6);
        double hl = Math.Sqrt(hx * hx + hy * hy + hz * hz);
        hx /= hl; hy /= hl; hz /= hl;
    }
}

// Energy table of an anisotropic GGX surface: E1 = single-scattering albedo with Fresnel = 1, the light one bounce keeps.
// What is missing (1 - E1) is the light that bounces between microfacets; the shader adds it back, so rough metal does not
// darken. Rows = azimuth of the direction from the grain, 0 to 90 deg (symmetric about both axes); entries = cos(angle).
public class AnisoTables_LIGHTING_SIMULATION_0
{
    public const int Rows = 8;    // LS_ANISO_ROWS
    private const int Grid = 64;  // 64 x 64 visible normals per entry
    public readonly double[][] E1 = new double[Rows][];
    public readonly double[][] Es = new double[Rows][];   // non-metal only: the surface's total reflectance (Fresnel included)
    public double AlphaX, AlphaY, E1Avg, EsAvg, MsScale, FInt;

    public void Compute(double roughness, double aspect)
    {
        AnisoMath_LIGHTING_SIMULATION_0.AlphaXY(roughness, aspect, out AlphaX, out AlphaY);
        int T = MaterialMath_LIGHTING_SIMULATION_0.TableSize;
        for (int j = 0; j < Rows; j++)
        {
            E1[j] = new double[T];
            double phi = j / (double)(Rows - 1) * 0.5 * Math.PI;
            for (int k = 0; k < T; k++) E1[j][k] = Albedo(MaterialMath_LIGHTING_SIMULATION_0.TableMu(k), phi, 0.0, true);
        }
        E1Avg = Average(E1);
    }

    // A non-metal with a grain also needs Es (how much the surface reflects, so the body gets only the rest), the
    // multiple-scattering strength and the share of body light the surface sends back inside.
    public void ComputeDielectric(double roughness, double aspect, double ior, bool exact, bool multipleScattering)
    {
        Compute(roughness, aspect);
        double n = Math.Max(ior, 1.0001);
        double F = MaterialMath_LIGHTING_SIMULATION_0.FresnelAverage(n, exact);
        MsScale = multipleScattering ? F * F * E1Avg / (1.0 - F * (1.0 - E1Avg)) : 0.0;
        int T = MaterialMath_LIGHTING_SIMULATION_0.TableSize;
        for (int j = 0; j < Rows; j++)
        {
            Es[j] = new double[T];
            double phi = j / (double)(Rows - 1) * 0.5 * Math.PI;
            for (int k = 0; k < T; k++) Es[j][k] = Albedo(MaterialMath_LIGHTING_SIMULATION_0.TableMu(k), phi, n, exact) + MsScale * (1.0 - E1[j][k]);
        }
        EsAvg = Average(Es);
        FInt = 1.0 - (1.0 - EsAvg) / (n * n);
    }

    private double Albedo(double mu, double phi, double ior, bool exact)   // ior 0 = Fresnel 1
    {
        mu = Math.Max(mu, MaterialMath_LIGHTING_SIMULATION_0.MinMu);
        double s = Math.Sqrt(1.0 - mu * mu);
        double vx = s * Math.Cos(phi), vy = s * Math.Sin(phi), vz = mu;
        double lv = AnisoMath_LIGHTING_SIMULATION_0.Lambda(vx, vy, vz, AlphaX, AlphaY);
        double sum = 0.0;
        for (int i = 0; i < Grid; i++)
            for (int j = 0; j < Grid; j++)
            {
                double ti = (i + 0.5) / Grid, tw = 2.0 * (1.0 - ti);   // u1 packed toward the tail, as MaterialMath.SpecularAlbedo
                double hx, hy, hz;
                AnisoMath_LIGHTING_SIMULATION_0.SampleVndf(vx, vy, vz, AlphaX, AlphaY, 1.0 - (1.0 - ti) * (1.0 - ti), (j + 0.5) / Grid, out hx, out hy, out hz);
                double voh = vx * hx + vy * hy + vz * hz;
                double lx = 2.0 * voh * hx - vx, ly = 2.0 * voh * hy - vy, lz = 2.0 * voh * hz - vz;
                if (lz <= 0.0) continue;
                double F = ior > 0.0 ? MaterialMath_LIGHTING_SIMULATION_0.Fresnel(voh, ior, exact) : 1.0;
                sum += F * tw * (1.0 + lv) / (1.0 + lv + AnisoMath_LIGHTING_SIMULATION_0.Lambda(lx, ly, lz, AlphaX, AlphaY));
            }
        return sum / (Grid * Grid);
    }

    // Bilinear read, twin of LS_Table2
    public double Lookup(double mu, double phi) { return Lookup(E1, mu, phi); }
    private static double Lookup(double[][] E1, double mu, double phi)
    {
        int T = MaterialMath_LIGHTING_SIMULATION_0.TableSize;
        double x = Math.Max(0.0, Math.Min(1.0, mu)) * (T - 1);
        int i = Math.Min((int)x, T - 2);
        double fx = x - i;
        double y = Math.Max(0.0, Math.Min(Rows - 1, phi / (0.5 * Math.PI) * (Rows - 1)));
        int j = Math.Min((int)y, Rows - 2);
        double fy = y - j;
        double a0 = E1[j][i] * (1.0 - fx) + E1[j][i + 1] * fx;
        double a1 = E1[j + 1][i] * (1.0 - fx) + E1[j + 1][i + 1] * fx;
        return a0 * (1.0 - fy) + a1 * fy;
    }

    // Average over all incoming directions (cosine weighted), with the same bilinear read the GPU uses
    private static double Average(double[][] table)
    {
        const int nm = 512, np = 48;
        double sum = 0.0;
        for (int i = 0; i < nm; i++)
        {
            double mu = (i + 0.5) / nm, s = 0.0;
            for (int j = 0; j < np; j++) s += Lookup(table, mu, (j + 0.5) / np * 0.5 * Math.PI);
            sum += mu * s / np;
        }
        return 2.0 * sum / nm;
    }
}

// ------------------------------------------------------------------ sheen (fibers, Charlie distribution)
public static class SheenMath_LIGHTING_SIMULATION_0
{
    public const double MinRoughness = 0.07;   // alpha >= 0.0049

    public static double Alpha(double roughness) { double r = Math.Max(MinRoughness, Math.Min(1.0, roughness)); return r * r; }

    // Estevez & Kulla 2017: D = (2 + 1/alpha) sin^(1/alpha)(theta_h) / (2 pi); twin of LS_CharlieD
    public static double D(double noh, double alpha)
    {
        double inv = 1.0 / alpha;
        return (2.0 + inv) * Math.Pow(Math.Max(1.0 - noh * noh, 0.0), 0.5 * inv) / (2.0 * Math.PI);
    }

    // Their fitted shadowing (the form published with glTF KHR_materials_sheen); twin of LS_CharlieL / LS_CharlieLambda
    private static double L(double x, double alpha)
    {
        double t = (1.0 - alpha) * (1.0 - alpha);
        double a = 21.5473 + (25.3245 - 21.5473) * t;
        double b = 3.82987 + (3.32435 - 3.82987) * t;
        double c = 0.19823 + (0.16801 - 0.19823) * t;
        double d = -1.97760 + (-1.27393 + 1.97760) * t;
        double e = -4.32054 + (-4.85967 + 4.32054) * t;
        double xc = x > 0.0 ? Math.Pow(x, c) : 0.0;
        return a / (1.0 + b * xc) + d * x + e;
    }

    public static double Lambda(double mu, double alpha)
    {
        return mu < 0.5 ? Math.Exp(L(mu, alpha)) : Math.Exp(2.0 * L(0.5, alpha) - L(1.0 - mu, alpha));
    }

    // The fiber layer's BRDF with white fibers, without the cosine (twin of LS_SheenBRDF)
    public static double Brdf(double vx, double vy, double vz, double lx, double ly, double lz, double alpha)
    {
        if (vz <= 0.0 || lz <= 0.0) return 0.0;
        double hz = (vz + lz) / Math.Sqrt(Math.Max(2.0 + 2.0 * (vx * lx + vy * ly + vz * lz), 1e-300));
        double V = 1.0 / ((1.0 + Lambda(vz, alpha) + Lambda(lz, alpha)) * 4.0 * vz * lz);
        return D(hz, alpha) * Math.Min(V, 1.0);
    }

    // Twin of LS_SheenLobePdf / LS_SheenLobeSample: half exact Charlie fiber normals, half uniform hemisphere
    public static double LobePdf(double vx, double vy, double vz, double lx, double ly, double lz, double alpha)
    {
        double hx = vx + lx, hy = vy + ly, hz = vz + lz, hl = Math.Sqrt(hx * hx + hy * hy + hz * hz);
        double pd = 0.0;
        if (hl > 0.0)
        {
            hx /= hl; hy /= hl; hz /= hl;
            double voh = vx * hx + vy * hy + vz * hz;
            if (voh > 0.0) pd = D(hz, alpha) * hz / (4.0 * voh);
        }
        return 0.5 * pd + 0.5 / (2.0 * Math.PI);
    }

    public static bool LobeSample(double vx, double vy, double vz, double alpha, double u0, double u1, double u2, out double lx, out double ly, out double lz)
    {
        if (u0 < 0.5)
        {
            double st = Math.Pow(Math.Max(u1, 1e-12), alpha / (1.0 + 2.0 * alpha)), ct = Math.Sqrt(Math.Max(1.0 - st * st, 0.0));
            double ph = 2.0 * Math.PI * u2;
            double hx = st * Math.Cos(ph), hy = st * Math.Sin(ph), hz = ct;
            double voh = vx * hx + vy * hy + vz * hz;
            lx = 2.0 * voh * hx - vx; ly = 2.0 * voh * hy - vy; lz = 2.0 * voh * hz - vz;
            return voh > 0.0 && lz > 0.0;
        }
        double z = u1, r = Math.Sqrt(Math.Max(1.0 - z * z, 0.0)), p2 = 2.0 * Math.PI * u2;
        lx = r * Math.Cos(p2); ly = r * Math.Sin(p2); lz = z;
        return z > 0.0;
    }

    // How the white fibers reflect light from cosine muV into r.Length equal bins of cos(angle): the reflected light per bin
    // (each row sums to the fibers' albedo at muV). sub points per bin, nphi azimuths over 0..pi (the lobe is symmetric).
    public static void Rows(double muV, double alpha, double[] r, int sub, int nphi)
    {
        int bins = r.Length;
        Array.Clear(r, 0, bins);
        muV = Math.Max(muV, MaterialMath_LIGHTING_SIMULATION_0.MinMu);
        double vx = Math.Sqrt(1.0 - muV * muV), vz = muV;
        double lamV = Lambda(vz, alpha), inv = 1.0 / alpha, dnorm = (2.0 + inv) / (2.0 * Math.PI);
        var cph = new double[nphi];
        for (int p = 0; p < nphi; p++) cph[p] = Math.Cos((p + 0.5) / nphi * Math.PI);
        for (int k = 0; k < bins; k++)
            for (int q = 0; q < sub; q++)
            {
                double mu = (k + (q + 0.5) / sub) / bins, s = Math.Sqrt(Math.Max(1.0 - mu * mu, 0.0));
                double V = Math.Min(1.0 / ((1.0 + lamV + Lambda(mu, alpha)) * 4.0 * vz * mu), 1.0);
                double acc = 0.0;
                for (int p = 0; p < nphi; p++)
                {
                    double vl = vx * s * cph[p] + vz * mu;
                    double hz2 = (vz + mu) * (vz + mu) / Math.Max(2.0 + 2.0 * vl, 1e-300);
                    acc += Math.Pow(Math.Max(1.0 - hz2, 0.0), 0.5 * inv);
                }
                r[k] += dnorm * V * acc * (2.0 * Math.PI / nphi) * mu / (sub * bins);
            }
    }

    // Albedo of white fibers toward cosine mu (integral of Brdf cos over the hemisphere)
    public static double Albedo(double mu, double alpha, int bins, int sub, int nphi)
    {
        var r = new double[bins];
        Rows(mu, alpha, r, sub, nphi);
        double s = 0.0;
        for (int k = 0; k < bins; k++) s += r[k];
        return s;
    }
}

// Sheen layer over a base: everything the GPU needs for one material with sheen, plus the C# twin of LS_EvalSheen.
//   Fibers of weight w (coverage) and color c intercept the share w Es(mu) of the light from each direction (Es = white
//   fibers' albedo) and reflect c times it with the Charlie lobe; the rest reaches the base unscattered. Light the base
//   sends up meets the fibers again from below (same lobe): it leaves, or is reflected back down to the base, again and again.
//   The exact sum of that (adding method on 128 cos(angle) bins, one linear solve per color) is the target; K per color,
//   solved by the square-root Sinkhorn step, makes the model f = w c S + (1 - w Es(v)) (1 - w Es(l)) K(v) K(l) f_base reflect
//   exactly that at every angle. White fibers over a white base: all the light (K white).
public class SheenModel_LIGHTING_SIMULATION_0
{
    public const int Bins = 128;
    public double Weight, Alpha, BaseLuminance, MaxResidual, RawMaxAlbedo;
    public readonly double[] Color = new double[3];
    public readonly double[] Albedo = new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize];   // slot 6: the fibers' albedo (after the scale)
    public readonly double[] Scale = new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize];    // slot 7: N, the lobe's scale per direction
    public readonly double[] KWhite = new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize];   // slot 8
    public readonly double[][] KColor = { new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize], new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize],
                                          new double[MaterialMath_LIGHTING_SIMULATION_0.TableSize] };   // slots 9-11
    public readonly double[][] ExactAlbedo = { new double[Bins], new double[Bins], new double[Bins] };   // layered system at the bin centers
    public ICoatBase_LIGHTING_SIMULATION_0 Base;

    // The fitted Charlie lobe reflects MORE light than it receives at grazing angles when the roughness is low (its albedo
    // reaches 1.4 at 89 deg for roughness 0.07). The lobe is therefore scaled by N(v) N(l), solved (square-root Sinkhorn)
    // so that its albedo is min(albedo, 1) at every angle: N = 1 wherever the fitted lobe keeps energy. Reciprocal.
    public void Compute(double weight, double[] color, double roughness, ICoatBase_LIGHTING_SIMULATION_0 baseModel)
    {
        Weight = Math.Max(0.0, Math.Min(1.0, weight));
        Alpha = SheenMath_LIGHTING_SIMULATION_0.Alpha(roughness);
        for (int c = 0; c < 3; c++) Color[c] = Math.Max(0.0, Math.Min(1.0, color[c]));
        Base = baseModel;
        MaxResidual = 0.0;
        int T = MaterialMath_LIGHTING_SIMULATION_0.TableSize, N = Bins;
        var avg = new double[3];
        baseModel.AverageAlbedo(avg);
        BaseLuminance = 0.2126 * avg[0] + 0.7152 * avg[1] + 0.0722 * avg[2];
        var mid = new double[N];
        for (int i = 0; i < N; i++) mid[i] = (i + 0.5) / N;

        // the fibers' reflection between bins (from above; from below it is the same), and its scale N
        var S = new double[N * N];
        var row = new double[N];
        var capped = new double[N];
        for (int i = 0; i < N; i++)
        {
            SheenMath_LIGHTING_SIMULATION_0.Rows(mid[i], Alpha, row, 4, 48);
            Array.Copy(row, 0, S, i * N, N);
            double e = 0.0;
            for (int k = 0; k < N; k++) e += row[k];
            capped[i] = Math.Min(e, 1.0);
        }
        double[] nb = SolveScale(S, capped);
        ToTableSq(nb, new double[N], Scale);
        RawMaxAlbedo = 0.0;
        for (int k = 0; k < T; k++)
        {
            SheenMath_LIGHTING_SIMULATION_0.Rows(MuSq(k), Alpha, row, 4, 48);
            double raw = 0.0, eff = 0.0;
            for (int j = 0; j < N; j++) { raw += row[j]; eff += row[j] * nb[j]; }
            RawMaxAlbedo = Math.Max(RawMaxAlbedo, raw);
            Albedo[k] = Scale[k] * eff;
        }
        for (int i = 0; i < N; i++)
            for (int k = 0; k < N; k++) S[i * N + k] *= nb[i] * nb[k];

        var tr = new double[N];   // fiber layer transmission (as the GPU reads the albedo table)
        var es = new double[N];   // w Es at the bin centers
        for (int i = 0; i < N; i++)
        {
            es[i] = Weight * LookupSq(Albedo, mid[i]);
            tr[i] = 1.0 - es[i];
        }
        // the base's reflection between bins: white and per color
        var Kw = new double[N * N];
        var Kc = new double[3][];
        for (int c = 0; c < 3; c++) Kc[c] = new double[N * N];
        var rr = new double[N];
        var gg = new double[N];
        var bb = new double[N];
        for (int i = 0; i < N; i++)
        {
            baseModel.KernelRows(mid[i], true, rr, gg, bb);
            Array.Copy(rr, 0, Kw, i * N, N);
            baseModel.KernelRows(mid[i], false, rr, gg, bb);
            Array.Copy(rr, 0, Kc[0], i * N, N);
            Array.Copy(gg, 0, Kc[1], i * N, N);
            Array.Copy(bb, 0, Kc[2], i * N, N);
        }
        // white fibers over a white base: everything comes back, so the base part must be 1 - w Es(v)
        double[] x = Sinkhorn(Kw, tr);
        ToTableSq(x, es, KWhite);
        if (Weight <= 0.0) return;
        for (int c = 0; c < 3; c++)
        {
            // u = (I - w c S Kc)^-1 tr: what finally leaves, per unit of light going up in each bin
            double wc = Weight * Color[c];
            var A = new double[N * N];
            var SK = new double[N];
            for (int j = 0; j < N; j++)
            {
                Array.Clear(SK, 0, N);
                for (int k = 0; k < N; k++)
                {
                    double s = S[j * N + k];
                    if (s == 0.0) continue;
                    for (int m = 0; m < N; m++) SK[m] += s * Kc[c][k * N + m];
                }
                for (int m = 0; m < N; m++) A[j * N + m] = (j == m ? 1.0 : 0.0) - wc * SK[m];
            }
            double[] u = CoatModel_LIGHTING_SIMULATION_0.Solve(A, tr, N);
            var target = new double[N];
            for (int v = 0; v < N; v++)
            {
                double sum = 0.0;
                for (int m = 0; m < N; m++) sum += Kc[c][v * N + m] * u[m];
                target[v] = tr[v] * sum;
                ExactAlbedo[c][v] = wc * LookupSq(Albedo, mid[v]) + target[v];
            }
            double[] xc = Sinkhorn(Kc[c], target);
            ToTableSq(xc, es, KColor[c]);
        }
    }

    // x_v (P x)_v = target_v by square-root Sinkhorn steps (as the coat's)
    private double[] Sinkhorn(double[] P, double[] target)
    {
        int N = target.Length;
        var x = new double[N];
        var xn = new double[N];
        for (int v = 0; v < N; v++) x[v] = Math.Max(target[v], 1e-12);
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
                resid = Math.Max(resid, Math.Abs(x[v] * s / t - 1.0));
                xn[v] = Math.Sqrt(x[v] * t / s);
            }
            double[] sw = x; x = xn; xn = sw;
        }
        MaxResidual = Math.Max(MaxResidual, resid);
        return x;
    }

    // x_v (P x)_v = target_v, starting from x = 1 (the answer when the target is the plain row sum)
    private double[] SolveScale(double[] P, double[] target)
    {
        int N = target.Length;
        var x = new double[N];
        var xn = new double[N];
        for (int v = 0; v < N; v++) x[v] = 1.0;
        double resid = 1.0;
        for (int it = 0; it < 2000 && resid > 1e-12; it++)
        {
            resid = 0.0;
            for (int v = 0; v < N; v++)
            {
                double s = 0.0;
                for (int j = 0; j < N; j++) s += P[v * N + j] * x[j];
                double t = target[v];
                if (t <= 1e-300 || s <= 1e-300) { xn[v] = x[v]; continue; }
                resid = Math.Max(resid, Math.Abs(x[v] * s / t - 1.0));
                xn[v] = Math.Sqrt(x[v] * t / s);
            }
            double[] sw = x; x = xn; xn = sw;
        }
        MaxResidual = Math.Max(MaxResidual, resid);
        return x;
    }

    public double AlbedoAt(double mu) { return LookupSq(Albedo, mu); }
    public double ScaleAt(double mu) { return LookupSq(Scale, mu); }

    // The sheen tables: entry k at cos(angle) = (k / (size - 1))^2, dense toward grazing (twin of LS_TableSq)
    public static double MuSq(int k) { double t = (double)k / (MaterialMath_LIGHTING_SIMULATION_0.TableSize - 1); return Math.Max(t * t, MaterialMath_LIGHTING_SIMULATION_0.MinMu); }

    public static double LookupSq(double[] table, double mu)
    {
        int T = MaterialMath_LIGHTING_SIMULATION_0.TableSize;
        double x = Math.Sqrt(Math.Max(0.0, Math.Min(1.0, mu))) * (T - 1);
        int i = Math.Min((int)x, T - 2);
        double f = x - i;
        return table[i] * (1.0 - f) + table[i + 1] * f;
    }

    // value / (1 - es) at the bin centers, then linear to the table points MuSq(k) (nearest bin at the ends)
    private static void ToTableSq(double[] x, double[] es, double[] table)
    {
        int N = x.Length;
        for (int k = 0; k < table.Length; k++)
        {
            double pos = MuSq(k) * N - 0.5;
            double v;
            if (pos <= 0.0) v = x[0] / Math.Max(1.0 - es[0], 1e-9);
            else if (pos >= N - 1) v = x[N - 1] / Math.Max(1.0 - es[N - 1], 1e-9);
            else
            {
                int i = (int)pos;
                double f = pos - i;
                v = x[i] / Math.Max(1.0 - es[i], 1e-9) * (1.0 - f) + x[i + 1] / Math.Max(1.0 - es[i + 1], 1e-9) * f;
            }
            table[k] = v;
        }
    }

    public double ExactAt(int c, double mu)
    {
        double x = Math.Max(0.0, Math.Min(1.0, mu)) * Bins - 0.5;
        if (x <= 0.0) return ExactAlbedo[c][0];
        if (x >= Bins - 1) return ExactAlbedo[c][Bins - 1];
        int i = (int)x;
        double f = x - i;
        return ExactAlbedo[c][i] * (1.0 - f) + ExactAlbedo[c][i + 1] * f;
    }

    // The BRDF per color with sheen: C# twin of LS_EvalSheen (base = Base, the isotropic base model)
    public void Eval(double vx, double vy, double vz, double lx, double ly, double lz, bool white, double[] f)
    {
        f[0] = 0.0; f[1] = 0.0; f[2] = 0.0;
        if (vz <= 0.0 || lz <= 0.0) return;
        var tmp = new double[3];
        Base.Eval(vx, vy, vz, lx, ly, lz, white, tmp);
        double s = Weight * SheenMath_LIGHTING_SIMULATION_0.Brdf(vx, vy, vz, lx, ly, lz, Alpha) * ScaleAt(vz) * ScaleAt(lz);
        double av = 1.0 - Weight * AlbedoAt(vz), al = 1.0 - Weight * AlbedoAt(lz);
        for (int c = 0; c < 3; c++)
        {
            double kv = LookupSq(white ? KWhite : KColor[c], vz);
            double kl = LookupSq(white ? KWhite : KColor[c], lz);
            f[c] = s * (white ? 1.0 : Color[c]) + av * al * kv * kl * tmp[c];
        }
    }
}

// ------------------------------------------------------------------ thin film
// Reflectance of a thin film per color. The film's spectrum is computed exactly (Airy sum of every reflection inside the
// film, s and p) at 72 bands of 5 nm from 380 to 740 nm and turned into R, G, B with the CIE 1931 color matching functions
// (multi-lobe fit of Wyman, Sloan & Shirley 2013, JCGT 2(2)) and the standard XYZ to linear sRGB matrix. Each color is
// normalized so that a flat spectrum gives itself (white-balanced to an even spectrum). The GPU reads it from a table built here (Table).
public static class ThinFilm_LIGHTING_SIMULATION_0
{
    public const int Bands = 72;
    public const double LambdaStart = 380.0, BandWidth = 5.0;
    public const double SwirlK = 2.0 * Math.PI / 0.6;   // swirl waves 6 mm long (LS_FILM_SWIRL_K)
    public static readonly double[][] Weight = new double[Bands][];   // [band][color], each color sums to 1
    public static readonly double[] InvLambda = new double[Bands];    // 1 / the band's shorter edge (1/nm)
    private static readonly double[] Norm = new double[3];            // integral of the raw weight per color over 380..740 nm

    static ThinFilm_LIGHTING_SIMULATION_0()
    {
        var raw = new double[3];
        const int sub = 20;
        for (int b = 0; b < Bands; b++)
        {
            Weight[b] = new double[3];
            InvLambda[b] = 1.0 / (LambdaStart + b * BandWidth);
            for (int q = 0; q < sub; q++)
            {
                RawWeight(LambdaStart + b * BandWidth + (q + 0.5) * BandWidth / sub, raw);
                for (int c = 0; c < 3; c++) Weight[b][c] += raw[c] * BandWidth / sub;
            }
        }
        for (int c = 0; c < 3; c++)
        {
            for (int b = 0; b < Bands; b++) Norm[c] += Weight[b][c];
            for (int b = 0; b < Bands; b++) Weight[b][c] /= Norm[c];
        }
    }

    private static double G(double x, double mu, double s1, double s2)
    {
        double t = (x - mu) / (x < mu ? s1 : s2);
        return Math.Exp(-0.5 * t * t);
    }

    // CIE 1931 2 deg color matching functions at wavelength l (nm), Wyman, Sloan & Shirley 2013 multi-lobe fit
    public static void Cmf(double l, out double x, out double y, out double z)
    {
        x = 1.056 * G(l, 599.8, 37.9, 31.0) + 0.362 * G(l, 442.0, 16.0, 26.7) - 0.065 * G(l, 501.1, 20.4, 26.2);
        y = 0.821 * G(l, 568.8, 46.9, 40.5) + 0.286 * G(l, 530.9, 16.3, 31.1);
        z = 1.217 * G(l, 437.0, 11.8, 36.0) + 0.681 * G(l, 459.0, 26.0, 13.8);
    }

    // Weight of wavelength l in linear sRGB red, green, blue (before normalization)
    public static void RawWeight(double l, double[] w)
    {
        double x, y, z;
        Cmf(l, out x, out y, out z);
        w[0] = 3.2404542 * x - 1.5371385 * y - 0.4985314 * z;
        w[1] = -0.9692660 * x + 1.8760108 * y + 0.0415560 * z;
        w[2] = 0.0556434 * x - 0.2040259 * y + 1.0572252 * z;
    }

    // The amplitudes of both interfaces for light from air at cosine c0 (s and p), and the film's cosine
    // Light arrives at cosine c0 from a medium of index n0 (air = 1; the body above a coat). (n0 sin)^2 is the same in every layer.
    private static void Amplitudes(double c0, double nf, double ns, out double aS, out double aP, out double bS, out double bP, out double cf, out double cs, double n0 = 1.0)
    {
        c0 = Math.Max(0.0, Math.Min(1.0, c0));
        double s2 = n0 * n0 * (1.0 - c0 * c0);
        cf = Math.Sqrt(Math.Max(1.0 - s2 / (nf * nf), 0.0));
        cs = Math.Sqrt(Math.Max(1.0 - s2 / (ns * ns), 0.0));
        aS = (n0 * c0 - nf * cf) / Math.Max(n0 * c0 + nf * cf, 1e-300);
        aP = (nf * c0 - n0 * cf) / Math.Max(nf * c0 + n0 * cf, 1e-300);
        bS = (nf * cf - ns * cs) / Math.Max(nf * cf + ns * cs, 1e-300);
        bP = (ns * cf - nf * cs) / Math.Max(ns * cf + nf * cs, 1e-300);
    }

    // Unpolarized reflectance at one wavelength (invLambda in 1/nm): exact Airy sum, s and p averaged
    public static double Airy(double c0, double nf, double ns, double d, double invLambda, double n0 = 1.0)
    {
        if (n0 * n0 * (1.0 - c0 * c0) >= ns * ns) return 1.0;   // total reflection: nothing reaches the substrate
        double aS, aP, bS, bP, cf, cs;
        Amplitudes(c0, nf, ns, out aS, out aP, out bS, out bP, out cf, out cs, n0);
        double cd = Math.Cos(4.0 * Math.PI * nf * d * cf * invLambda);
        double rs = (aS * aS + bS * bS + 2.0 * aS * bS * cd) / (1.0 + aS * aS * bS * bS + 2.0 * aS * bS * cd);
        double rp = (aP * aP + bP * bP + 2.0 * aP * bP * cd) / (1.0 + aP * aP * bP * bP + 2.0 * aP * bP * cd);
        return 0.5 * (rs + rp);
    }

    // Transmittance at one wavelength for one polarization (p = true: p), from the Airy transmission sum
    // t = t01 t12 e^(i delta / 2) / (1 + r01 r12 e^(i delta)), T = (ns cos_s) / cos_0 |t|^2: independent of the reflection formula
    public static double AiryT(double c0, double nf, double ns, double d, double invLambda, bool p)
    {
        double aS, aP, bS, bP, cf, cs;
        Amplitudes(c0, nf, ns, out aS, out aP, out bS, out bP, out cf, out cs);
        c0 = Math.Max(0.0, Math.Min(1.0, c0));
        double t01 = p ? 2.0 * c0 / (nf * c0 + cf) : 2.0 * c0 / (c0 + nf * cf);
        double t12 = p ? 2.0 * nf * cf / (ns * cf + nf * cs) : 2.0 * nf * cf / (nf * cf + ns * cs);
        double r01 = p ? aP : aS, r12 = p ? bP : bS;
        double cd = Math.Cos(4.0 * Math.PI * nf * d * cf * invLambda);
        double den = 1.0 + r01 * r01 * r12 * r12 + 2.0 * r01 * r12 * cd;
        return ns * cs / Math.Max(c0, 1e-300) * t01 * t01 * t12 * t12 / den;
    }

    // Antiderivative of D / (2 (s3 + s1 cos x)), continuous for every x: atan(q tan(x/2)) written without the tangent's
    // branch cut (an exact hit on it used to flip a color to zero at a few thicknesses). q > 0, so the denominator is > 0.
    private static double Prim(double x, double q)
    {
        return 0.5 * x + Math.Atan((q - 1.0) * Math.Sin(x) / ((q + 1.0) + (1.0 - q) * Math.Cos(x)));
    }

    // Exact average of (s0 + s1 cos x) / (s3 + s1 cos x) for x from x0 to x1
    private static double BandAvg(double s0, double s1, double s3, double D, double P0, double P1, double x0, double x1)
    {
        double span = x0 - x1;
        if (span > 1e-3 && D > 1e-4) return 1.0 + (s0 - s3) * 2.0 * (P0 - P1) / (D * span);
        double cd = Math.Cos(0.5 * (x0 + x1));
        return (s0 + s1 * cd) / (s3 + s1 * cd);
    }

    // R, G, B of the film, each 5 nm band averaged exactly, clipped to 0..1
    public static void Reflectance(double c0, double nf, double ns, double d, double[] rgb, double n0 = 1.0)
    {
        if (n0 * n0 * (1.0 - c0 * c0) >= ns * ns) { rgb[0] = 1.0; rgb[1] = 1.0; rgb[2] = 1.0; return; }   // total reflection
        double aS, aP, bS, bP, cf, cs;
        Amplitudes(c0, nf, ns, out aS, out aP, out bS, out bP, out cf, out cs, n0);
        double s0 = aS * aS + bS * bS, s1 = 2.0 * aS * bS, s3 = 1.0 + aS * aS * bS * bS;
        double p0 = aP * aP + bP * bP, p1 = 2.0 * aP * bP, p3 = 1.0 + aP * aP * bP * bP;
        double Ds = Math.Sqrt(Math.Max(s3 * s3 - s1 * s1, 0.0)), Dp = Math.Sqrt(Math.Max(p3 * p3 - p1 * p1, 0.0));
        double qs = Math.Max(1e-6, Math.Min(1e6, Math.Sqrt(Math.Max(s3 - s1, 0.0) / Math.Max(s3 + s1, 1e-12))));
        double qp = Math.Max(1e-6, Math.Min(1e6, Math.Sqrt(Math.Max(p3 - p1, 0.0) / Math.Max(p3 + p1, 1e-12))));
        double k = 4.0 * Math.PI * nf * d * cf;
        double x0 = k * InvLambda[0], Ps0 = Prim(x0, qs), Pp0 = Prim(x0, qp);
        rgb[0] = 0.0; rgb[1] = 0.0; rgb[2] = 0.0;
        for (int b = 0; b < Bands; b++)
        {
            double x1 = k * InvLambda[b] / (1.0 + BandWidth * InvLambda[b]);
            double Ps1 = Prim(x1, qs), Pp1 = Prim(x1, qp);
            double r = 0.5 * (BandAvg(s0, s1, s3, Ds, Ps0, Ps1, x0, x1) + BandAvg(p0, p1, p3, Dp, Pp0, Pp1, x0, x1));
            for (int c = 0; c < 3; c++) rgb[c] += Weight[b][c] * r;
            x0 = x1; Ps0 = Ps1; Pp0 = Pp1;
        }
        for (int c = 0; c < 3; c++) rgb[c] = Math.Max(0.0, Math.Min(1.0, rgb[c]));
    }

    // A film on a metal (anodized titanium, heat-tinted steel). The film-to-metal reflection uses the metal's complex index
    // N = n + ik, with q = sqrt(N^2 - sin^2) (Im q >= 0): s (nf cf - q) / (nf cf + q), p (N^2 cf - nf q) / (N^2 cf + nf q),
    // the same sign conventions as Amplitudes. With r12 = rho e^(i phi) the Airy sum keeps the form used in Reflectance with
    // the phase shifted by phi, so every band is still averaged exactly. Each color uses that color's n and k over the whole
    // spectrum, as the bare metal does, so a film of zero thickness gives exactly the metal's own Fresnel reflectance.
    public static void ReflectanceMetal(double c0, double nf, double[] nRgb, double[] kRgb, double d, double[] rgb)
    {
        c0 = Math.Max(0.0, Math.Min(1.0, c0));
        double s2 = 1.0 - c0 * c0;
        double cf = Math.Sqrt(Math.Max(1.0 - s2 / (nf * nf), 0.0));
        double aS = (c0 - nf * cf) / Math.Max(c0 + nf * cf, 1e-300);
        double aP = (nf * c0 - cf) / Math.Max(nf * c0 + cf, 1e-300);
        double kd = 4.0 * Math.PI * nf * d * cf;
        for (int c = 0; c < 3; c++)
        {
            var N2 = new System.Numerics.Complex(nRgb[c] * nRgb[c] - kRgb[c] * kRgb[c], 2.0 * nRgb[c] * kRgb[c]);
            var q = System.Numerics.Complex.Sqrt(N2 - s2);
            if (q.Imaginary < 0.0) q = -q;
            var rs = (nf * cf - q) / (nf * cf + q);
            var rp = (N2 * cf - nf * q) / (N2 * cf + nf * q);
            double rhoS = rs.Magnitude, phS = rs.Phase, rhoP = rp.Magnitude, phP = rp.Phase;
            double s0 = aS * aS + rhoS * rhoS, s1 = 2.0 * aS * rhoS, s3 = 1.0 + aS * aS * rhoS * rhoS;
            double p0 = aP * aP + rhoP * rhoP, p1 = 2.0 * aP * rhoP, p3 = 1.0 + aP * aP * rhoP * rhoP;
            double Ds = Math.Sqrt(Math.Max(s3 * s3 - s1 * s1, 0.0)), Dp = Math.Sqrt(Math.Max(p3 * p3 - p1 * p1, 0.0));
            double qs = Math.Max(1e-6, Math.Min(1e6, Math.Sqrt(Math.Max(s3 - s1, 0.0) / Math.Max(s3 + s1, 1e-12))));
            double qp = Math.Max(1e-6, Math.Min(1e6, Math.Sqrt(Math.Max(p3 - p1, 0.0) / Math.Max(p3 + p1, 1e-12))));
            double x0 = kd * InvLambda[0], Ps0 = Prim(x0 + phS, qs), Pp0 = Prim(x0 + phP, qp), sum = 0.0;
            for (int b = 0; b < Bands; b++)
            {
                double x1 = kd * InvLambda[b] / (1.0 + BandWidth * InvLambda[b]);
                double Ps1 = Prim(x1 + phS, qs), Pp1 = Prim(x1 + phP, qp);
                double r = 0.5 * (BandAvg(s0, s1, s3, Ds, Ps0, Ps1, x0 + phS, x1 + phS) + BandAvg(p0, p1, p3, Dp, Pp0, Pp1, x0 + phP, x1 + phP));
                sum += Weight[b][c] * r;
                x0 = x1; Ps0 = Ps1; Pp0 = Pp1;
            }
            rgb[c] = Math.Max(0.0, Math.Min(1.0, sum));
        }
    }

    // The GPU table for a film on a metal: same layout as Table (read by LS_FilmReflectance)
    public static float[] TableMetal(double nf, double[] nRgb, double[] kRgb, double dMax)
    {
        dMax = Math.Max(dMax, 1e-3);
        int rows = TableRows(dMax);
        var t = new float[TableCos * rows * 3];
        double dm = dMax;
        System.Threading.Tasks.Parallel.For(0, rows, j =>
        {
            var rgb = new double[3];
            double D = dm * j / (rows - 1);
            for (int i = 0; i < TableCos; i++)
            {
                double u = (double)i / (TableCos - 1), c0 = Math.Max(u * u, 1e-4);
                double cf = Math.Sqrt(Math.Max(1.0 - (1.0 - c0 * c0) / (nf * nf), 0.0));
                ReflectanceMetal(c0, nf, nRgb, kRgb, D / Math.Max(cf, 1e-3), rgb);
                int o = (j * TableCos + i) * 3;
                t[o] = (float)rgb[0]; t[o + 1] = (float)rgb[1]; t[o + 2] = (float)rgb[2];
            }
        });
        return t;
    }

    // A stack of clear layers on a clear substrate (pearl, jewel beetle shell, interference paint). Transfer matrix per
    // wavelength and polarization (Born and Wolf; Macleod): layers from the air side, indices n[j], thicknesses d[j] (nm) times
    // scale. R, G, B: each 5 nm band is the mean of 'sub' wavelengths, weighted like the single film. Air above, no absorption.
    public const int Sub = 4;

    public static double StackMono(double c0, double[] n, double[] d, double ns, double scale, double lam)
    {
        c0 = Math.Max(c0, 1e-4);
        double s2 = 1.0 - c0 * c0, sum = 0.0;
        double cs = Math.Sqrt(Math.Max(1.0 - s2 / (ns * ns), 0.0));
        for (int pol = 0; pol < 2; pol++)
        {
            var a = System.Numerics.Complex.One; var b = System.Numerics.Complex.Zero;
            var c = System.Numerics.Complex.Zero; var e = System.Numerics.Complex.One;
            for (int j = 0; j < n.Length; j++)
            {
                double cj = Math.Sqrt(Math.Max(1.0 - s2 / (n[j] * n[j]), 0.0));
                double eta = pol == 0 ? n[j] * cj : n[j] / Math.Max(cj, 1e-9);
                double del = 2.0 * Math.PI * n[j] * d[j] * scale * cj / lam, cd = Math.Cos(del), sd = Math.Sin(del);
                var m12 = new System.Numerics.Complex(0.0, sd / eta); var m21 = new System.Numerics.Complex(0.0, eta * sd);
                var na = a * cd + b * m21; var nb = a * m12 + b * cd;
                var nc = c * cd + e * m21; var nd = c * m12 + e * cd;
                a = na; b = nb; c = nc; e = nd;
            }
            double eta0 = pol == 0 ? c0 : 1.0 / c0, etaS = pol == 0 ? ns * cs : ns / Math.Max(cs, 1e-9);
            var B = a + b * etaS; var C = c + e * etaS;
            var r = (eta0 * B - C) / (eta0 * B + C);
            sum += r.Magnitude * r.Magnitude;
        }
        return 0.5 * sum;
    }

    public static void ReflectanceStack(double c0, double[] n, double[] d, double ns, double scale, double[] rgb, int sub = Sub)
    {
        rgb[0] = 0.0; rgb[1] = 0.0; rgb[2] = 0.0;
        for (int band = 0; band < Bands; band++)
        {
            double avg = 0.0;
            for (int q = 0; q < sub; q++) avg += StackMono(c0, n, d, ns, scale, LambdaStart + band * BandWidth + (q + 0.5) * BandWidth / sub);
            avg /= sub;
            for (int k = 0; k < 3; k++) rgb[k] += Weight[band][k] * avg;
        }
        for (int k = 0; k < 3; k++) rgb[k] = Math.Max(0.0, Math.Min(1.0, rgb[k]));
    }

    // The table for a stack: same layout as Table, but the thickness axis is the stack's scale x 100 (nm of the Top / Bottom
    // settings: 100 = the layers as listed), 1 nm per row, and no angle correction (each layer has its own angle).
    public static float[] TableStack(double[] n, double[] d, double ns, double dMax)
    {
        dMax = Math.Max(dMax, 1e-3);
        int rows = Math.Max(64, Math.Min(2048, (int)Math.Ceiling(dMax) + 1));
        var t = new float[TableCos * rows * 3];
        double dm = dMax;
        System.Threading.Tasks.Parallel.For(0, rows, j =>
        {
            var rgb = new double[3];
            double scale = dm * j / (rows - 1) / 100.0;
            for (int i = 0; i < TableCos; i++)
            {
                double u = (double)i / (TableCos - 1), c0 = Math.Max(u * u, 1e-4);
                ReflectanceStack(c0, n, d, ns, scale, rgb);
                int o = (j * TableCos + i) * 3;
                t[o] = (float)rgb[0]; t[o + 1] = (float)rgb[1]; t[o + 2] = (float)rgb[2];
            }
        });
        return t;
    }

    // Reference: the same weights integrated every 'step' nm over 380..740 nm (not the band quadrature), not clipped
    public static void ReferenceReflectance(double c0, double nf, double ns, double d, double step, double[] rgb)
    {
        var w = new double[3];
        rgb[0] = 0.0; rgb[1] = 0.0; rgb[2] = 0.0;
        int n = (int)Math.Round(Bands * BandWidth / step);
        for (int i = 0; i < n; i++)
        {
            double l = LambdaStart + (i + 0.5) * step;
            RawWeight(l, w);
            double r = Airy(c0, nf, ns, d, 1.0 / l);
            for (int c = 0; c < 3; c++) rgb[c] += w[c] * r * step / Norm[c];
        }
    }

    // Twin of LS_FilmThickness: top at the top of the object, bottom at the bottom, times 1 + swirl x (unit RMS pattern)
    public static double Thickness(double top, double bottom, double swirl, uint seed, double px, double py, double pz)
    {
        double len = Math.Sqrt(px * px + py * py + pz * pz);
        double y = len > 1e-6 ? py / len : 0.0;
        double d = bottom + (top - bottom) * (0.5 + 0.5 * y);
        if (swirl > 0.0)
        {
            double s = 0.0;
            for (int i = 0; i < 8; i++)
            {
                double dx, dy, dz, k, ph;
                MaterialMath_LIGHTING_SIMULATION_0.WaveComponent(seed, i, SwirlK, out dx, out dy, out dz, out k, out ph);
                s += Math.Sin(k * (dx * px + dy * py + dz * pz) + ph);
            }
            d *= Math.Max(1.0 + swirl * 0.5 * s, 0.0);
        }
        return d;
    }

    // The table the GPU reads (one per film material): R, G, B at TableCos x TableRows(dMax) points over the cosine in air c0
    // and the optical thickness D = d x cos(angle inside the film), 0 to dMax. In these coordinates the interference
    // oscillates only along D, with the same period at every angle; along c0 only the amplitudes change (dense toward
    // grazing: c0 = u^2). D step about 2.5 nm. Order: [(iD x TableCos + iC) x 3 + color]. Read by LS_FilmReflectance in the
    // .hlsl; twin of that read: Lookup. Built on all CPU cores.
    public const int TableCos = 64;   // LS_FILM_COS

    public static int TableRows(double dMax) { return Math.Max(64, Math.Min(2048, (int)Math.Ceiling(Math.Max(dMax, 1e-3) / 2.5) + 1)); }

    public static float[] Table(double nf, double ns, double dMax)
    {
        dMax = Math.Max(dMax, 1e-3);
        int rows = TableRows(dMax);
        var t = new float[TableCos * rows * 3];
        double dm = dMax;
        System.Threading.Tasks.Parallel.For(0, rows, j =>
        {
            var rgb = new double[3];
            double D = dm * j / (rows - 1);
            for (int i = 0; i < TableCos; i++)
            {
                double u = (double)i / (TableCos - 1), c0 = Math.Max(u * u, 1e-4);
                double cf = Math.Sqrt(Math.Max(1.0 - (1.0 - c0 * c0) / (nf * nf), 0.0));
                Reflectance(c0, nf, ns, D / Math.Max(cf, 1e-3), rgb);
                int o = (j * TableCos + i) * 3;
                t[o] = (float)rgb[0]; t[o + 1] = (float)rgb[1]; t[o + 2] = (float)rgb[2];
            }
        });
        return t;
    }

    // Bilinear lookup as the GPU does it (cosine in air c0, thickness d)
    public static void Lookup(float[] table, double c0, double nf, double d, double dMax, double[] rgb, bool stack = false)
    {
        int rows = table.Length / (TableCos * 3);
        c0 = Math.Max(0.0, Math.Min(1.0, c0));
        double cf = stack ? 1.0 : Math.Sqrt(Math.Max(1.0 - (1.0 - c0 * c0) / (nf * nf), 0.0));
        double x = Math.Sqrt(c0) * (TableCos - 1), y = Math.Max(0.0, Math.Min(1.0, d * cf / Math.Max(dMax, 1e-3))) * (rows - 1);
        int i = Math.Min((int)x, TableCos - 2), j = Math.Min((int)y, rows - 2);
        double fx = x - i, fy = y - j;
        for (int c = 0; c < 3; c++)
        {
            double a = table[(j * TableCos + i) * 3 + c] * (1.0 - fx) + table[(j * TableCos + i + 1) * 3 + c] * fx;
            double b = table[((j + 1) * TableCos + i) * 3 + c] * (1.0 - fx) + table[((j + 1) * TableCos + i + 1) * 3 + c] * fx;
            rgb[c] = a * (1.0 - fy) + b * fy;
        }
    }
}

// A film on a dielectric (oil on water): the boundary's specular albedo per color as the GPU computes it (LS_FilmEs) and its
// hemispherical average over the film thickness, from 0 to DMax on Points points (slots 11-16). The body coupling uses them,
// so a white body behind a clear film sends back what the film lets in.
public class FilmCoupling_LIGHTING_SIMULATION_0
{
    public const int Points = 64;   // LS_FILM_POINTS
    public double FilmIor, DMax;
    public readonly double[][] EsAvg = { new double[Points], new double[Points], new double[Points] };
    public DielectricTables_LIGHTING_SIMULATION_0 T;
    public float[] StackTable;   // set for a stack: R is read from its table (ThinFilm.TableStack) instead of the single film

    public void Compute(DielectricTables_LIGHTING_SIMULATION_0 t, double filmIor, double dMax)
    {
        T = t;
        FilmIor = filmIor;
        DMax = Math.Max(dMax, 1e-3);
        var e = new double[3];
        const int nm = 256;
        for (int p = 0; p < Points; p++)
        {
            double d = DMax * p / (Points - 1);
            double s0 = 0.0, s1 = 0.0, s2 = 0.0;
            for (int i = 0; i < nm; i++)
            {
                double mu = (i + 0.5) / nm;
                FilmEs(mu, d, e);
                s0 += e[0] * mu; s1 += e[1] * mu; s2 += e[2] * mu;
            }
            EsAvg[0][p] = 2.0 * s0 / nm; EsAvg[1][p] = 2.0 * s1 / nm; EsAvg[2][p] = 2.0 * s2 / nm;
        }
    }

    // Twin of LS_FilmEs
    public void FilmEs(double mu, double d, double[] rgb)
    {
        double ms = T.MsScale * (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(T.E1, 0, mu));
        double ss = T.SpecularAlbedoAt(mu) - ms;
        double F = MaterialMath_LIGHTING_SIMULATION_0.Fresnel(mu, T.Ior, T.Exact);
        var R = new double[3];
        if (StackTable != null) ThinFilm_LIGHTING_SIMULATION_0.Lookup(StackTable, mu, FilmIor, d, DMax, R, true);
        else ThinFilm_LIGHTING_SIMULATION_0.Reflectance(mu, FilmIor, T.Ior, d, R);
        for (int c = 0; c < 3; c++) rgb[c] = ss * R[c] / Math.Max(F, 1e-6) + ms;
    }

    // Twin of LS_FilmFInt
    public void FInt(double d, double[] rgb)
    {
        double x = Math.Max(0.0, Math.Min(1.0, d / DMax)) * (Points - 1);
        int i = Math.Min((int)x, Points - 2);
        double f = x - i;
        for (int c = 0; c < 3; c++) rgb[c] = 1.0 - (1.0 - (EsAvg[c][i] * (1.0 - f) + EsAvg[c][i + 1] * f)) * T.InvEta2;
    }

    // Twin of LS_EvalDielectricX with a film (isotropic): f per color, rho = body albedo per color (white: 1)
    public void Eval(double d, double[] rho, double vx, double vy, double vz, double lx, double ly, double lz, double[] f)
    {
        f[0] = 0.0; f[1] = 0.0; f[2] = 0.0;
        if (vz <= 0.0 || lz <= 0.0) return;
        double alpha = MaterialMath_LIGHTING_SIMULATION_0.Alpha(T.Roughness), a2 = alpha * alpha;
        double hx = vx + lx, hy = vy + ly, hz = vz + lz, hl = Math.Sqrt(hx * hx + hy * hy + hz * hz);
        hx /= hl; hy /= hl; hz /= hl;
        var R = new double[3];
        ThinFilm_LIGHTING_SIMULATION_0.Reflectance(vx * hx + vy * hy + vz * hz, FilmIor, T.Ior, d, R);
        double dd = hz * hz * (a2 - 1.0) + 1.0;
        double D = a2 / (Math.PI * dd * dd);
        double G = 1.0 / (1.0 + MaterialMath_LIGHTING_SIMULATION_0.GgxLambda(vz, a2) + MaterialMath_LIGHTING_SIMULATION_0.GgxLambda(lz, a2));
        double ms = T.MsScale > 0.0 ? T.MsScale * (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(T.E1, 0, vz)) * (1.0 - MaterialMath_LIGHTING_SIMULATION_0.TableLookup(T.E1, 0, lz))
                                      / (Math.PI * Math.Max(1.0 - T.E1Avg, 1e-6)) : 0.0;
        var ev = new double[3];
        var el = new double[3];
        var fi = new double[3];
        FilmEs(vz, d, ev);
        FilmEs(lz, d, el);
        FInt(d, fi);
        double shape = T.InvEta2 * T.NormalizationAt(vz) * T.NormalizationAt(lz) * MaterialMath_LIGHTING_SIMULATION_0.EonWhite(vx, vy, vz, lx, ly, lz, T.DiffuseRoughness);
        for (int c = 0; c < 3; c++)
        {
            double multi = rho[c] / Math.Max(1.0 - rho[c] * fi[c], 1e-6);
            f[c] = R[c] * D * G / (4.0 * vz * lz) + ms + multi * (1.0 - ev[c]) * (1.0 - el[c]) * shape;
        }
    }
}

// ------------------------------------------------------------------ subsurface
// A thick flat piece of a scattering medium (index n, Henyey-Greenstein phase g) lit straight on: the light enters with
// 1 - F0, scatters, and leaves through the surface with 1 - F(cos) from inside (total internal reflection included) or is
// reflected back in. One random walk WITHOUT absorption records after how many scatterings N each path leaves (hist[N]);
// with single-scattering albedo a the reflectance is then sum hist[N] a^N, for every a at once. Distances in mean free paths.
// "Subsurface color" = this reflectance (specular part excluded, as the dielectric's observed albedo); SolveAlbedo inverts it.
// Paths are followed for at most MaxEvents scatterings. Without absorption all the light that enters leaves at last, so the
// light still inside then (hist[0]) is known exactly: 1 - F0 minus what left. It leaves later with the first-passage law of a
// random walk, density proportional to N^(-3/2); that tail is added in closed form (Tail). So even nearly white media invert well.
public static class SubsurfaceMath_LIGHTING_SIMULATION_0
{
    public const int MaxEvents = 4000, Paths = 20000;
    private static readonly Dictionary<long, double[]> Cache = new Dictionary<long, double[]>();

    public static double[] ExitHistogram(double n, double g)
    {
        long key = (long)Math.Round(n * 10000.0) * 1000000L + (long)Math.Round((g + 1.0) * 10000.0);
        double[] hist;
        lock (Cache) { if (Cache.TryGetValue(key, out hist)) return hist; }
        hist = new double[MaxEvents + 1];
        var rng = new Random(12345);
        double w0 = 1.0 - MaterialMath_LIGHTING_SIMULATION_0.FresnelExact(1.0, n);
        for (int p = 0; p < Paths; p++)
        {
            double z = 0.0, cz = 1.0;   // depth below the surface, cosine of the direction with the inward normal
            int N = 0;
            while (true)
            {
                z += cz * -Math.Log(1.0 - rng.NextDouble());
                if (z <= 0.0)
                {
                    if (rng.NextDouble() >= MaterialMath_LIGHTING_SIMULATION_0.FresnelExact(-cz, 1.0 / n)) { hist[N] += w0; break; }
                    z = -z; cz = -cz;   // reflected back in: the rest of the step continues mirrored
                    continue;
                }
                if (++N > MaxEvents) break;
                double ct = MaterialMath_LIGHTING_SIMULATION_0.SampleHGCos(g, rng.NextDouble());
                double st = Math.Sqrt(Math.Max(1.0 - ct * ct, 0.0)), sz = Math.Sqrt(Math.Max(1.0 - cz * cz, 0.0));
                cz = Math.Max(-1.0, Math.Min(1.0, cz * ct + sz * st * Math.Cos(2.0 * Math.PI * rng.NextDouble())));
            }
        }
        double left = 0.0;
        for (int i = 1; i <= MaxEvents; i++) { hist[i] /= Paths; left += hist[i]; }
        hist[0] = Math.Max(w0 - left, 0.0);   // still inside after MaxEvents scatterings: leaves later (Tail)
        lock (Cache) { Cache[key] = hist; }
        return hist;
    }

    // Share of the late light (density N^(-3/2) beyond M scatterings) that survives with albedo a: integral form, log grid
    public static double Tail(double albedo, int M)
    {
        if (albedo >= 1.0) return 1.0;
        double beta = -Math.Log(Math.Max(albedo, 1e-300)), x0 = M + 0.5, num = 0.0, den = 0.0;
        const double ds = 0.05;
        for (int i = 0; i < 1200; i++)
        {
            double x = x0 * Math.Exp((i + 0.5) * ds), w = ds / Math.Sqrt(x);
            num += w * Math.Exp(-beta * x);
            den += w;
        }
        return num / den;
    }

    public static double Reflectance(double[] hist, double albedo)
    {
        double s = 0.0, p = 1.0;
        for (int i = 1; i < hist.Length; i++)
        {
            p *= albedo;
            s += hist[i] * p;
            if (p < 1e-12) break;
        }
        return s + hist[0] * Tail(albedo, hist.Length - 1);
    }

    // Single-scattering albedo that gives this color (thick piece, light straight on). clamped: the color is above what a
    // medium that absorbs nothing gives with this index (albedo 1 is used).
    public static double SolveAlbedo(double color, double n, double g, out bool clamped)
    {
        double[] hist = ExitHistogram(n, g);
        double max = Reflectance(hist, 1.0);
        clamped = color >= max;
        if (clamped) return 1.0;
        if (color <= 0.0) return 0.0;
        double lo = 0.0, hi = 1.0;
        for (int it = 0; it < 60; it++)
        {
            double mid = 0.5 * (lo + hi);
            if (Reflectance(hist, mid) < color) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    public static double MaxColor(double n, double g) { return Reflectance(ExitHistogram(n, g), 1.0); }

    // Independent check: the same thick piece walked WITH absorption (each scattering keeps the light with probability = albedo),
    // a fresh random sequence, no histogram
    public static double DirectSlab(double albedo, double n, double g, int paths, int seed)
    {
        var rng = new Random(seed);
        double w0 = 1.0 - MaterialMath_LIGHTING_SIMULATION_0.FresnelExact(1.0, n), left = 0.0;
        for (int p = 0; p < paths; p++)
        {
            double z = 0.0, cz = 1.0;
            for (int N = 0; N <= 1000000; )
            {
                z += cz * -Math.Log(1.0 - rng.NextDouble());
                if (z <= 0.0)
                {
                    if (rng.NextDouble() >= MaterialMath_LIGHTING_SIMULATION_0.FresnelExact(-cz, 1.0 / n)) { left += w0; break; }
                    z = -z; cz = -cz;
                    continue;
                }
                N++;
                if (rng.NextDouble() >= albedo) break;   // absorbed
                double ct = MaterialMath_LIGHTING_SIMULATION_0.SampleHGCos(g, rng.NextDouble());
                double st = Math.Sqrt(Math.Max(1.0 - ct * ct, 0.0)), sz = Math.Sqrt(Math.Max(1.0 - cz * cz, 0.0));
                cz = Math.Max(-1.0, Math.Min(1.0, cz * ct + sz * st * Math.Cos(2.0 * Math.PI * rng.NextDouble())));
            }
        }
        return left / paths;
    }
}

// ------------------------------------------------------------------ glow by temperature
// Planck's law for a black body at temperature T, weighted by the CIE 1931 color-matching functions (the same fit the
// thin film uses, ThinFilm.Cmf), 380 to 780 nm in 1 nm steps, gives XYZ; the standard matrix gives linear sRGB.
// Color(): that color scaled to luminance Y = 1. A color outside the sRGB range (below about 1000 K) has a negative
// channel; it is clipped to 0 and reported. Luminance(): relative Y, used when brightness follows temperature.
public static class Blackbody_LIGHTING_SIMULATION_0
{
    private const double C2 = 1.4387769e7;   // second radiation constant hc/k, in nm K

    private static void Xyz(double T, out double X, out double Y, out double Z)
    {
        X = Y = Z = 0.0;
        T = Math.Max(T, 100.0);
        for (int i = 0; i <= 400; i++)
        {
            double l = 380.0 + i, x, y, z;
            double b = Math.Pow(l * 1e-3, -5.0) / (Math.Exp(C2 / (l * T)) - 1.0);   // relative spectral radiance
            ThinFilm_LIGHTING_SIMULATION_0.Cmf(l, out x, out y, out z);
            X += b * x; Y += b * y; Z += b * z;
        }
    }

    public static double Luminance(double T) { double X, Y, Z; Xyz(T, out X, out Y, out Z); return Y; }

    public static void Chromaticity(double T, out double cx, out double cy)
    {
        double X, Y, Z;
        Xyz(T, out X, out Y, out Z);
        double s = X + Y + Z;
        cx = X / s; cy = Y / s;
    }

    public static void Color(double T, double[] rgb, out bool clipped)
    {
        double X, Y, Z;
        Xyz(T, out X, out Y, out Z);
        X /= Y; Z /= Y; Y = 1.0;
        rgb[0] = 3.2404542 * X - 1.5371385 * Y - 0.4985314 * Z;
        rgb[1] = -0.9692660 * X + 1.8760108 * Y + 0.0415560 * Z;
        rgb[2] = 0.0556434 * X - 0.2040259 * Y + 1.0572252 * Z;
        clipped = false;
        for (int c = 0; c < 3; c++) if (rgb[c] < 0.0) { rgb[c] = 0.0; clipped = true; }
    }
}

// ------------------------------------------------------------------ patterns (#7): a second material painted onto the first
// Twin of LS_PatternMask in the .hlsl: the same integer hash and the same steps (the GPU in float, this in double). A point is
// given in scene units from the object's center (1 unit = 10 mm); q = point x freq is in pattern cells (freq = 10 / size mm).
// The result m (0 to 1) is the share of the second material there; the path tracer takes the second material with that
// probability at each hit, so the image converges to the exact mix.
//   Noise:    Perlin's improved gradient noise (2002): 12 edge gradients picked by a PCG hash of the lattice point and the
//             seed, quintic fade. About -1 to 1, mean 0, standard deviation 0.270.
//   Fbm:      4 octaves (frequency x2, weight x0.5, each with its own seed and offset), standard deviation 0.311; FbmNorm
//             scales it to 1, so turbulence 1 moves a vein or ring by about one spacing.
//   Veins:    s = q . axis + turbulence x FbmNorm x fbm(q x Wander); d = 2 x distance from s to the nearest whole number (0 on
//             a vein's line, 1 midway). m = 1 - ramp(edge0, edge1, d). d is spread evenly, so the share is exactly the coverage.
//             The wander noise is 4 times coarser than the spacing: veins bend smoothly, the finer octaves add detail.
//   Rings:    the same with s = the distance from the axis line through the object's center.
//   Patches:  f = noise(q) + turbulence x (fbm(q) - noise(q)); m = ramp(edge0, edge1, f), edges solved so the mean is the coverage.
//   Speckles: grains = the cells of random points (27 neighbor cells searched); a grain is the second material with probability
//             'cover'. The soft edge comes from F2 - F1, the difference of the distances to the two nearest points.
//   Cracks:   m = 1 - ramp(edge0, edge1, F2 - F1): the borders between grains, edges solved so the mean is the coverage.
public static class PatternMath_LIGHTING_SIMULATION_0
{
    public const int Veins = 0, Rings = 1, Patches = 2, Speckles = 3, Cracks = 4;
    public const int Octaves = 4;
    public const double FbmNorm = 3.2131;      // 1 / standard deviation of Fbm, measured over 400 000 points (LS_PAT_FBM_NORM)
    public const double Wander = 0.25;         // veins and rings wander on a noise 4 times coarser than their spacing (LS_PAT_WANDER)
    public const int EdgeSamples = 20000;      // points used to solve the edges and to measure the share

    private static uint H(uint v) { return MaterialMath_LIGHTING_SIMULATION_0.PcgHash(v); }
    private static double U(uint v) { return (H(v) >> 8) * (1.0 / 16777216.0); }   // LS_HashU

    public static uint Cell(int x, int y, int z, uint sh) { unchecked { return H((uint)x + H((uint)y + H((uint)z + sh))); } }

    private static double Grad(uint hc, double x, double y, double z)
    {
        uint k = hc & 15u;
        double u = k < 8u ? x : y;
        double v = k < 4u ? y : ((k == 12u || k == 14u) ? x : z);
        return ((k & 1u) == 0u ? u : -u) + ((k & 2u) == 0u ? v : -v);
    }

    private static double Fade(double t) { return t * t * t * (t * (t * 6.0 - 15.0) + 10.0); }
    private static double Lerp(double a, double b, double t) { return a + (b - a) * t; }

    public static double Noise(double x, double y, double z, uint sh)
    {
        double fx = Math.Floor(x), fy = Math.Floor(y), fz = Math.Floor(z);
        int ix = (int)fx, iy = (int)fy, iz = (int)fz;
        double ux = x - fx, uy = y - fy, uz = z - fz;
        double wx = Fade(ux), wy = Fade(uy), wz = Fade(uz);
        double n000 = Grad(Cell(ix, iy, iz, sh), ux, uy, uz);
        double n100 = Grad(Cell(ix + 1, iy, iz, sh), ux - 1.0, uy, uz);
        double n010 = Grad(Cell(ix, iy + 1, iz, sh), ux, uy - 1.0, uz);
        double n110 = Grad(Cell(ix + 1, iy + 1, iz, sh), ux - 1.0, uy - 1.0, uz);
        double n001 = Grad(Cell(ix, iy, iz + 1, sh), ux, uy, uz - 1.0);
        double n101 = Grad(Cell(ix + 1, iy, iz + 1, sh), ux - 1.0, uy, uz - 1.0);
        double n011 = Grad(Cell(ix, iy + 1, iz + 1, sh), ux, uy - 1.0, uz - 1.0);
        double n111 = Grad(Cell(ix + 1, iy + 1, iz + 1, sh), ux - 1.0, uy - 1.0, uz - 1.0);
        return Lerp(Lerp(Lerp(n000, n100, wx), Lerp(n010, n110, wx), wy),
                    Lerp(Lerp(n001, n101, wx), Lerp(n011, n111, wx), wy), wz);
    }

    // Sum of the octaves; first = the first octave alone
    public static double Fbm(double x, double y, double z, uint sh, out double first)
    {
        double s = 0.0, a = 1.0, k = 1.0;
        first = 0.0;
        for (int o = 0; o < Octaves; o++)
        {
            double n = Noise(x * k + o * 0.5317, y * k + o * 0.2913, z * k + o * 0.7871, unchecked(sh + (uint)o * 1013904223u));
            if (o == 0) first = n;
            s += a * n;
            a *= 0.5;
            k *= 2.0;
        }
        return s;
    }

    // The two nearest grain points (distances d1 <= d2) and whether their grains are the second material (a1, a2: 1 or 0).
    // jitter 0 = points at the cell centers, 1 = anywhere in the cell.
    public static void Cells(double x, double y, double z, uint sh, double jitter, double cover,
                             out double d1, out double d2, out double a1, out double a2)
    {
        double fx = Math.Floor(x), fy = Math.Floor(y), fz = Math.Floor(z);
        int ix = (int)fx, iy = (int)fy, iz = (int)fz;
        double ux = x - fx, uy = y - fy, uz = z - fz;
        d1 = 1e9; d2 = 1e9; a1 = 0.0; a2 = 0.0;
        for (int k = 0; k < 27; k++)
        {
            int ox = k % 3 - 1, oy = (k / 3) % 3 - 1, oz = k / 9 - 1;
            uint hc = Cell(ix + ox, iy + oy, iz + oz, sh);
            double px = ox + 0.5 + jitter * (U(hc) - 0.5);
            double py = oy + 0.5 + jitter * (U(unchecked(hc + 1u)) - 0.5);
            double pz = oz + 0.5 + jitter * (U(unchecked(hc + 2u)) - 0.5);
            double dx = px - ux, dy = py - uy, dz = pz - uz;
            double dd = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            double a = U(unchecked(hc + 3u)) < cover ? 1.0 : 0.0;
            if (dd < d1) { d2 = d1; a2 = a1; d1 = dd; a1 = a; }
            else if (dd < d2) { d2 = dd; a2 = a; }
        }
    }

    // smoothstep(a, b, x); a hard step at a when b <= a (LS_PatRamp)
    public static double Ramp(double a, double b, double x)
    {
        if (b > a)
        {
            double t = Math.Min(Math.Max((x - a) / (b - a), 0.0), 1.0);
            return t * t * (3.0 - 2.0 * t);
        }
        return x >= a ? 1.0 : 0.0;
    }

    // Share of the second material at q (in pattern cells), from the record values
    public static double MaskQ(int type, double turb, double e0, double e1, double cover, double ax, double ay, double az, uint sh,
                               double x, double y, double z)
    {
        double first;
        if (type == Veins || type == Rings)
        {
            double dt = x * ax + y * ay + z * az, s;
            if (type == Veins) s = dt;
            else
            {
                double rx = x - dt * ax, ry = y - dt * ay, rz = z - dt * az;
                s = Math.Sqrt(rx * rx + ry * ry + rz * rz);
            }
            if (turb > 0.0) s += turb * FbmNorm * Fbm(x * Wander, y * Wander, z * Wander, sh, out first);
            double fr = (s + 0.5) - Math.Floor(s + 0.5);
            double d = Math.Abs(fr - 0.5) * 2.0;
            return 1.0 - Ramp(e0, e1, d);
        }
        if (type == Patches)
        {
            double full = Fbm(x, y, z, sh, out first);
            return Ramp(e0, e1, first + turb * (full - first));
        }
        double d1, d2, a1, a2;
        Cells(x, y, z, sh, turb, cover, out d1, out d2, out a1, out a2);
        if (type == Speckles)
        {
            double sm = Ramp(e0, e1, d2 - d1);
            return a1 == a2 ? a1 : (a1 > 0.5 ? 0.5 + 0.5 * sm : 0.5 - 0.5 * sm);
        }
        return 1.0 - Ramp(e0, e1, d2 - d1);
    }

    // The same at a point in scene units from the object's center (what the shader computes at h.p - h.c)
    public static double Mask(int type, double freq, double turb, double e0, double e1, double cover, double ax, double ay, double az,
                              uint sh, double px, double py, double pz)
    {
        return MaskQ(type, turb, e0, e1, cover, ax, ay, az, sh, px * freq, py * freq, pz * freq);
    }

    // Point i of a fixed set spread over a cube 64 cells wide around the center (from the hash: the same on every machine)
    public static void Point(int i, out double x, out double y, out double z)
    {
        uint b = unchecked((uint)i * 3u + 0x9E3779B9u);
        x = (U(b) - 0.5) * 64.0;
        y = (U(unchecked(b + 1u)) - 0.5) * 64.0;
        z = (U(unchecked(b + 2u)) - 0.5) * 64.0;
    }

    // Patches: the noise mix; cracks: the distance difference to the two nearest grain points
    private static double Value(int type, double turb, uint sh, double x, double y, double z)
    {
        double first;
        if (type == Patches)
        {
            double full = Fbm(x, y, z, sh, out first);
            return first + turb * (full - first);
        }
        double d1, d2, a1, a2;
        Cells(x, y, z, sh, turb, 0.0, out d1, out d2, out a1, out a2);
        return d2 - d1;
    }

    // The record values of a pattern: the turbulence as the shader uses it (speckles and cracks: the jitter, at most 1), the two
    // edges of the soft step, and the share of grains (speckles). Veins and rings: closed form, the share is exactly the
    // coverage. Patches and cracks: the edges are solved (bisection) so the mean share over EdgeSamples points is the coverage.
    public static void Edges(int type, double coverage, double softness, double turbulence, uint sh,
                             out double turb, out double e0, out double e1, out double cover)
    {
        coverage = Math.Min(Math.Max(coverage, 0.0), 1.0);
        softness = Math.Min(Math.Max(softness, 0.0), 1.0);
        turb = type >= Speckles ? Math.Min(Math.Max(turbulence, 0.0), 1.0) : Math.Max(turbulence, 0.0);
        cover = coverage;
        e0 = 0.0; e1 = 0.0;
        if (type == Veins || type == Rings)
        {
            double w = softness * 2.0 * Math.Min(coverage, 1.0 - coverage);
            e0 = coverage - 0.5 * w; e1 = coverage + 0.5 * w;
            return;
        }
        if (type == Speckles) { e1 = 0.5 * softness; return; }
        bool high = type == Patches;   // patches: the second material where the value is high; cracks: where it is low
        if (coverage <= 0.0) { e0 = e1 = high ? 1e9 : -1.0; return; }
        if (coverage >= 1.0) { e0 = e1 = high ? -1e9 : 1e9; return; }
        var v = new double[EdgeSamples];
        double mean = 0.0, sq = 0.0;
        for (int i = 0; i < v.Length; i++)
        {
            double x, y, z;
            Point(i, out x, out y, out z);
            v[i] = Value(type, turb, sh, x, y, z);
            mean += v[i]; sq += v[i] * v[i];
        }
        mean /= v.Length;
        double sd = Math.Sqrt(Math.Max(sq / v.Length - mean * mean, 0.0));
        var sorted = (double[])v.Clone();
        Array.Sort(sorted);
        double q = high ? 1.0 - coverage : coverage;
        double t0 = sorted[Math.Min(Math.Max((int)Math.Round(q * (v.Length - 1)), 0), v.Length - 1)];
        double w2 = high ? softness * 2.0 * sd : softness * Math.Max(t0, 0.0);   // cracks: the blend scales with the crack width
        double lo = sorted[0] - w2 - 1.0, hi = sorted[v.Length - 1] + w2 + 1.0;
        for (int it = 0; it < 80; it++)
        {
            double t = 0.5 * (lo + hi), s = 0.0;
            for (int i = 0; i < v.Length; i++)
            {
                double r = Ramp(t - 0.5 * w2, t + 0.5 * w2, v[i]);
                s += high ? r : 1.0 - r;
            }
            s /= v.Length;
            if (high ? s > coverage : s < coverage) lo = t; else hi = t;   // patches: the share falls as t rises; cracks: it rises
        }
        double tt = 0.5 * (lo + hi);
        e0 = tt - 0.5 * w2; e1 = tt + 0.5 * w2;
    }

    // Mean share of the second material over n points of a second fixed set (not the one the edges were solved on)
    public static double Share(int type, double turb, double e0, double e1, double cover, double ax, double ay, double az, uint sh, int n)
    {
        double s = 0.0;
        for (int i = 0; i < n; i++)
        {
            double x, y, z;
            Point(1000000 + i, out x, out y, out z);
            s += MaskQ(type, turb, e0, e1, cover, ax, ay, az, sh, x, y, z);
        }
        return s / n;
    }
}
