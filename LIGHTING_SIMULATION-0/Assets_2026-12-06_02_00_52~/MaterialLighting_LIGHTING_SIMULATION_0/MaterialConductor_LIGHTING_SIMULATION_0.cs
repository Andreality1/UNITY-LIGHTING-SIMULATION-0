using UnityEngine;

// Archetype 1 - CONDUCTOR (metals: gold, copper, aluminum, silver, raw steel).
// Create one with right-click in the Project panel > Create > Lighting Simulation > Conductor Material.
//
// How the light behaves (same model in Material_LIGHTING_SIMULATION_0.hlsl and MaterialMath_LIGHTING_SIMULATION_0.cs):
//   Free electrons absorb the light that tries to enter the metal and re-radiate it at the surface: there is NO diffuse
//   part. All reflection happens at the surface, governed by the complex refractive index n + i k of each color: the exact
//   conductor Fresnel equations give the tint of the reflections (gold, copper) or a neutral color (silver, aluminum) and
//   the high reflectance already at normal incidence, rising to 100 % at grazing. Roughness spreads the reflection (GGX
//   microfacets), and the light that bounces between microfacets is kept per color (Kulla-Conty). What is not reflected
//   is absorbed by the metal.
[CreateAssetMenu(menuName = "Lighting Simulation/Conductor Material", fileName = "Conductor_New", order = 1)]
public class MaterialConductor_LIGHTING_SIMULATION_0 : MaterialBase_LIGHTING_SIMULATION_0
{
    public enum MetalInput { MeasuredNK = 0, Color = 1 }
    [Header("Conductor (metal)")]
    [Tooltip("Measured n, k: type the measured optical constants. Color: give the color straight on and the edge tint; n and k are computed (Gulbrandsen 2014). For alloys without measured data.")]
    [SerializeField] private MetalInput inputMode = MetalInput.MeasuredNK;
    [Tooltip("Color mode: reflectance straight on per channel (linear). This is the metal color. Capped at 0.99.")]
    [SerializeField] private Color reflectivity = new Color(0.91f, 0.78f, 0.42f, 1f);
    [Tooltip("Color mode: tint toward grazing angles per channel (0..1). Higher = brighter, whiter edge.")]
    [SerializeField] private Color edgeTint = new Color(0.95f, 0.93f, 0.75f, 1f);
    [Tooltip("Real part n of the complex refractive index, per color channel: x = red (about 650 nm), y = green (about 550 nm), z = blue (about 450 nm).")]
    [SerializeField] private Vector3 refractiveIndexN = new Vector3(0.18299f, 0.42108f, 1.3734f);
    [Tooltip("Extinction coefficient k (imaginary part of the index), per channel. Large k = strong reflection.")]
    [SerializeField] private Vector3 extinctionK = new Vector3(3.4242f, 2.3459f, 1.7704f);
    [Tooltip("Surface roughness. 0 = polished mirror, 1 = very rough (brushed / sandblasted look). GGX alpha = roughness^2 (min 0.02).")]
    [SerializeField, Range(0.0f, 1.0f)] private float roughness = 0.2f;
    [Tooltip("Keep the light that bounces between microfacets (Kulla-Conty). Off: rough metals come out too dark.")]
    [SerializeField] private bool multipleScattering = true;

    [Header("Results (calculated - edits are ignored)")]
    [SerializeField] private string status;
    [Tooltip("Reflectance at normal incidence per channel = ((n-1)^2 + k^2) / ((n+1)^2 + k^2). This is the metal's color.")]
    [SerializeField] private Color f0;
    [Tooltip("Light absorbed by the metal at normal incidence, per channel (1 - F0).")]
    [SerializeField] private Color absorbedAtNormal;
    [Tooltip("Total reflectance (Fresnel + roughness + multiple scattering) by viewing angle, per channel.")]
    [SerializeField] private string[] reflectanceByAngle;
    [Tooltip("Reflectance with F = 1: shows that roughness itself loses no light (single + multiple scattering = 100 %).")]
    [SerializeField] private string[] whiteFurnace;
    [Tooltip("Fresnel reflectance of the polished metal by angle, per channel.")]
    [SerializeField] private string[] fresnelTable;

    [System.NonSerialized] private ConductorTables_LIGHTING_SIMULATION_0 _t;

    private static readonly float[] ResultAngles = { 0, 30, 45, 60, 75, 85 };
    private static readonly float[] FresnelAngles = { 0, 30, 45, 60, 70, 75, 80, 85, 89 };

    public override int Archetype => 1;   // LS_MAT_CONDUCTOR
    public Vector3 N => NEff;
    public Vector3 K => KEff;
    // n and k actually used: measured, or from the two colors (Gulbrandsen 2014, JCGT 3(4)):
    // n = g(1-r)/(1+r) + (1-g)(1+sqrt r)/(1-sqrt r),  k = sqrt((r(n+1)^2 - (n-1)^2) / (1-r)); F0 comes back as exactly r.
    public Vector3 NEff { get { if (inputMode == MetalInput.MeasuredNK) return refractiveIndexN; Vector3 n, k; FromColor(out n, out k); return n; } }
    public Vector3 KEff { get { if (inputMode == MetalInput.MeasuredNK) return extinctionK; Vector3 n, k; FromColor(out n, out k); return k; } }
    private void FromColor(out Vector3 n, out Vector3 k)
    {
        n = Vector3.zero; k = Vector3.zero;
        for (int c = 0; c < 3; c++)
        {
            double r = System.Math.Min(System.Math.Max(reflectivity[c], 0.0), 0.99), g = System.Math.Min(System.Math.Max(edgeTint[c], 0.0), 1.0);
            double sr = System.Math.Sqrt(r);
            double nn = g * (1.0 - r) / (1.0 + r) + (1.0 - g) * (1.0 + sr) / (1.0 - sr);
            double kk = System.Math.Sqrt(System.Math.Max((r * (nn + 1.0) * (nn + 1.0) - (nn - 1.0) * (nn - 1.0)) / (1.0 - r), 0.0));
            n[c] = (float)nn; k[c] = (float)kk;
        }
    }
    public float Roughness => roughness;
    public bool MultipleScattering => multipleScattering;
    public ConductorTables_LIGHTING_SIMULATION_0 Tables { get { EnsureComputed(); return _t; } }

    // ------------------------------------------------------------------ clearcoat support
    // Under a coat of index nc the metal's Fresnel is that of n / nc + i k / nc (the coat is the metal's outside).
    public override bool SupportsClearcoat => true;

    // ------------------------------------------------------------------ thin film on the metal (anodized titanium, heat-tinted steel)
    // The film's table and straight-on reflectance use the metal's complex index (ThinFilm.ReflectanceMetal). Slots 28-33: the
    // film's reflectance averaged over all directions (cosine weighted) at 64 thicknesses from 0 to the largest, per color,
    // for the light that bounces between microfacets (LS_EvalConductorFilm).
    public override bool SupportsThinFilm => true;
    [System.NonSerialized] private double[][] _filmFavg;
    private double[] NArray { get { Vector3 v = NEff; return new double[] { v.x, v.y, v.z }; } }
    private double[] KArray { get { Vector3 v = KEff; return new double[] { v.x, v.y, v.z }; } }
    protected override float[] BuildFilmTable(double nf, double dMax) { return ThinFilm_LIGHTING_SIMULATION_0.TableMetal(nf, NArray, KArray, dMax); }
    protected override void FilmStraightOn(double nf, double d, double[] rgb) { ThinFilm_LIGHTING_SIMULATION_0.ReflectanceMetal(1.0, nf, NArray, KArray, d, rgb); }

    private void RecalculateFilm()
    {
        _filmFavg = null;
        if (!ThinFilmActive) return;
        double nf = System.Math.Max(ThinFilm.ior, 1.0f), dMax = System.Math.Max(FilmMaxThickness, 1e-3f);
        double[] n = NArray, k = KArray;
        int P = FilmCoupling_LIGHTING_SIMULATION_0.Points;
        var avg = new[] { new double[P], new double[P], new double[P] };
        System.Threading.Tasks.Parallel.For(0, P, p =>
        {
            var rgb = new double[3];
            double d = dMax * p / (P - 1), s0 = 0.0, s1 = 0.0, s2 = 0.0;
            const int nm = 128;
            for (int i = 0; i < nm; i++)
            {
                double mu = (i + 0.5) / nm;
                ThinFilm_LIGHTING_SIMULATION_0.ReflectanceMetal(mu, nf, n, k, d, rgb);
                s0 += rgb[0] * mu; s1 += rgb[1] * mu; s2 += rgb[2] * mu;
            }
            avg[0][p] = 2.0 * s0 / nm; avg[1][p] = 2.0 * s1 / nm; avg[2][p] = 2.0 * s2 / nm;
        });
        _filmFavg = avg;
    }

    protected override void AddFilmResults(System.Collections.Generic.List<string> lines)
    {
        double nf = System.Math.Max(ThinFilm.ior, 1.0f);
        var top = new double[3];
        var bottom = new double[3];
        FilmStraightOn(nf, ThinFilm.thicknessTopNM, top);
        FilmStraightOn(nf, ThinFilm.thicknessBottomNM, bottom);
        lines.Add(string.Format("Thin film on the metal: straight on, at the top ({0:F0} nm) R {1:F3}  G {2:F3}  B {3:F3}; at the bottom ({4:F0} nm) R {5:F3}  G {6:F3}  B {7:F3}",
                                ThinFilm.thicknessTopNM, top[0], top[1], top[2], ThinFilm.thicknessBottomNM, bottom[0], bottom[1], bottom[2]));
        lines.Add("Thin film on the metal: the oxide is treated as clear; each color uses that color's n and k across its range.");
    }

    // ------------------------------------------------------------------ anisotropy
    // Its own energy table over (angle, azimuth from the grain), and the multiple-scattering color from that table's average.
    public override bool SupportsAnisotropy => true;
    [System.NonSerialized] private AnisoTables_LIGHTING_SIMULATION_0 _aniso;
    [System.NonSerialized] private Vector3 _anisoMs;

    private void RecalculateAnisotropy()
    {
        if (!AnisotropyActive) return;
        if (_aniso == null) _aniso = new AnisoTables_LIGHTING_SIMULATION_0();
        _aniso.Compute(roughness, AnisoMath_LIGHTING_SIMULATION_0.Aspect(Anisotropy.amount));
        for (int c = 0; c < 3; c++)
        {
            double fa = _t.FresnelAvg[c], e = _aniso.E1Avg;
            _anisoMs[c] = multipleScattering ? (float)(fa * fa * e / (1.0 - fa * (1.0 - e))) : 0.0f;
        }
    }

    protected override void AddAnisotropyResults(System.Collections.Generic.List<string> lines)
    {
        lines.Add(string.Format("Anisotropy: roughness alpha along the grain {0:F4}, across it {1:F4}: the highlight is about {2:F1} times longer across the grain",
                                _aniso.AlphaX, _aniso.AlphaY, _aniso.AlphaY / _aniso.AlphaX));
    }

    protected override ICoatBase_LIGHTING_SIMULATION_0 CoatBaseModel(double coatIor)
    {
        double nc = System.Math.Max(coatIor, 1.0001);
        var t = new ConductorTables_LIGHTING_SIMULATION_0();
        t.Compute(roughness, new[] { NEff.x / nc, NEff.y / nc, NEff.z / nc },
                  new[] { KEff.x / nc, KEff.y / nc, KEff.z / nc }, multipleScattering);
        return new ConductorCoatBase_LIGHTING_SIMULATION_0(t);
    }

    protected override ICoatBase_LIGHTING_SIMULATION_0 AirBaseModel() { return new ConductorCoatBase_LIGHTING_SIMULATION_0(_t); }

    protected override MaterialBase_LIGHTING_SIMULATION_0 CreateUnderCoatVariant(double coatIor)
    {
        float nc = Mathf.Max((float)coatIor, 1.0001f);
        var copy = Instantiate(this);
        copy.hideFlags = HideFlags.HideAndDontSave;
        copy.ClearCapabilities();
        copy.refractiveIndexN = NEff / nc;
        copy.inputMode = MetalInput.MeasuredNK;
        copy.extinctionK = KEff / nc;
        copy.MarkChanged();
        return copy;
    }

    protected override void Recalculate()
    {
        if (_t == null) _t = new ConductorTables_LIGHTING_SIMULATION_0();
        double[] n = { NEff.x, NEff.y, NEff.z };
        double[] k = { KEff.x, KEff.y, KEff.z };
        _t.Compute(roughness, n, k, multipleScattering);

        status = "OK";
        for (int c = 0; c < 3; c++)
        {
            if (n[c] <= 0.0 || k[c] < 0.0) status = "n must be > 0 and k >= 0 in every channel.";
            else if (k[c] < 0.5) status = "k below 0.5 in a channel: that is not a metal (use a Dielectric material).";
        }
        if (inputMode == MetalInput.Color && status == "OK")
            status = string.Format("OK. From color: n {0:F4} / {1:F4} / {2:F4}, k {3:F4} / {4:F4} / {5:F4}", n[0], n[1], n[2], k[0], k[1], k[2]);

        f0 = new Color((float)_t.F0[0], (float)_t.F0[1], (float)_t.F0[2], 1.0f);
        absorbedAtNormal = new Color(1.0f - f0.r, 1.0f - f0.g, 1.0f - f0.b, 1.0f);
        reflectanceByAngle = new string[ResultAngles.Length];
        whiteFurnace = new string[ResultAngles.Length];
        for (int i = 0; i < ResultAngles.Length; i++)
        {
            double mu = Mathf.Cos(ResultAngles[i] * Mathf.Deg2Rad);
            reflectanceByAngle[i] = string.Format("{0,2:F0} deg: R {1,6:F2} %  G {2,6:F2} %  B {3,6:F2} %", ResultAngles[i],
                                                  _t.ReflectanceAt(0, mu) * 100.0, _t.ReflectanceAt(1, mu) * 100.0, _t.ReflectanceAt(2, mu) * 100.0);
            double e1 = MaterialMath_LIGHTING_SIMULATION_0.TableLookup(_t.E1, 0, mu);
            whiteFurnace[i] = string.Format("{0,2:F0} deg: {1,7:F2} %  (single scattering {2:F2} + multiple {3:F2})", ResultAngles[i],
                                            _t.WhiteFurnaceAt(mu) * 100.0, e1 * 100.0, (_t.WhiteFurnaceAt(mu) - e1) * 100.0);
        }
        fresnelTable = new string[FresnelAngles.Length];
        for (int i = 0; i < FresnelAngles.Length; i++)
        {
            double c = Mathf.Cos(FresnelAngles[i] * Mathf.Deg2Rad);
            fresnelTable[i] = string.Format("{0,2:F0} deg: R {1,6:F2} %  G {2,6:F2} %  B {3,6:F2} %", FresnelAngles[i],
                                            MaterialMath_LIGHTING_SIMULATION_0.FresnelConductor(c, n[0], k[0]) * 100.0,
                                            MaterialMath_LIGHTING_SIMULATION_0.FresnelConductor(c, n[1], k[1]) * 100.0,
                                            MaterialMath_LIGHTING_SIMULATION_0.FresnelConductor(c, n[2], k[2]) * 100.0);
        }
        RecalculateAnisotropy();
        RecalculateFilm();
    }

    protected override void FillGpu(ref Gpu g, float[] tables, int tableOffset)
    {
        g.albedo = new Vector3((float)_t.F0[0], (float)_t.F0[1], (float)_t.F0[2]);   // shown by the Body Albedo view
        g.roughness = Mathf.Clamp01(roughness);
        g.fresnelExact = 1.0f;
        g.e1Avg = (float)_t.E1Avg;
        g.eta = new Vector3((float)_t.N[0], (float)_t.N[1], (float)_t.N[2]);
        g.extinction = new Vector3((float)_t.K[0], (float)_t.K[1], (float)_t.K[2]);
        g.msColor = new Vector3((float)_t.MsColor[0], (float)_t.MsColor[1], (float)_t.MsColor[2]);
        for (int i = 0; i < TableSize; i++)
        {
            tables[tableOffset + i] = (float)_t.E1[i];
            tables[tableOffset + TableSize + i] = (float)_t.EsLuminance[i];
            tables[tableOffset + 2 * TableSize + i] = 1.0f;   // diffuse normalization: no diffuse part
        }
        if (AnisotropyActive && _aniso != null)
        {
            g.e1Avg = (float)_aniso.E1Avg;
            g.msColor = _anisoMs;
            for (int j = 0; j < AnisoTables_LIGHTING_SIMULATION_0.Rows; j++)
                for (int i = 0; i < TableSize; i++)
                    tables[tableOffset + (SlotAnisoE1 + j) * TableSize + i] = (float)_aniso.E1[j][i];
        }
        if (ThinFilmActive && _filmFavg != null)
            for (int c = 0; c < 3; c++)
                for (int p = 0; p < FilmCoupling_LIGHTING_SIMULATION_0.Points; p++)
                    tables[tableOffset + SlotFilm * TableSize + c * FilmCoupling_LIGHTING_SIMULATION_0.Points + p] = (float)_filmFavg[c][p];
    }
}
