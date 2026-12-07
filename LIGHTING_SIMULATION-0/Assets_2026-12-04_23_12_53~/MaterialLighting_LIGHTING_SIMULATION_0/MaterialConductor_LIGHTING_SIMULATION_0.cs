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
    [Header("Conductor (metal)")]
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
    public Vector3 N => refractiveIndexN;
    public Vector3 K => extinctionK;
    public float Roughness => roughness;
    public bool MultipleScattering => multipleScattering;
    public ConductorTables_LIGHTING_SIMULATION_0 Tables { get { EnsureComputed(); return _t; } }

    // ------------------------------------------------------------------ clearcoat support
    // Under a coat of index nc the metal's Fresnel is that of n / nc + i k / nc (the coat is the metal's outside).
    public override bool SupportsClearcoat => true;
    public override bool SupportsAnisotropy => true;
    public override bool SupportsSheen => true;

    // ------------------------------------------------------------------ anisotropy support
    // The 2D table E1 (single scattering, F = 1) of the anisotropic surface; Kulla-Conty per color from its average.
    [System.NonSerialized] private AnisoTables_LIGHTING_SIMULATION_0 _aniso;
    [System.NonSerialized] private double[] _anisoMs = new double[3];
    public AnisoTables_LIGHTING_SIMULATION_0 AnisoData { get { EnsureComputed(); return AnisotropyActive ? _aniso : null; } }
    public double[] AnisoMsColor { get { EnsureComputed(); return _anisoMs; } }

    private void RecalculateLayers()
    {
        if (!AnisotropyActive) return;
        if (_aniso == null) _aniso = new AnisoTables_LIGHTING_SIMULATION_0();
        _aniso.Compute(roughness, AnisoMath_LIGHTING_SIMULATION_0.Aspect(Anisotropy.amount), false, 1.5, true, multipleScattering);
        for (int c = 0; c < 3; c++)
        {
            double fa = _t.FresnelAvg[c];
            _anisoMs[c] = multipleScattering ? fa * fa * _aniso.E1Avg / (1.0 - fa * (1.0 - _aniso.E1Avg)) : 0.0;
        }
    }

    protected override void AddCapabilityResults(System.Collections.Generic.List<string> lines)
    {
        if ((CurrentCapFlags & CapAnisotropy) == 0 || _aniso == null) return;
        lines.Add(string.Format("Anisotropy: alpha along the grain {0:F4}, across it {1:F4} (isotropic {2:F4}): the highlight is about {3:F1} times longer across the grain than along it",
                                _aniso.AlphaX, _aniso.AlphaY, MaterialMath_LIGHTING_SIMULATION_0.Alpha(roughness), _aniso.AlphaY / _aniso.AlphaX));
        lines.Add(string.Format("Anisotropy: single-scattering albedo straight on {0:F2} %, at 70 deg along the grain {1:F2} %, across it {2:F2} %; the rest is kept by the multiple-scattering term (white furnace 100 %)",
                                AnisoTables_LIGHTING_SIMULATION_0.Lookup(_aniso.E1, 1.0, 0.0) * 100.0, AnisoTables_LIGHTING_SIMULATION_0.Lookup(_aniso.E1, System.Math.Cos(70.0 * System.Math.PI / 180.0), 0.0) * 100.0,
                                AnisoTables_LIGHTING_SIMULATION_0.Lookup(_aniso.E1, System.Math.Cos(70.0 * System.Math.PI / 180.0), 0.5 * System.Math.PI) * 100.0));
    }

    protected override ICoatBase_LIGHTING_SIMULATION_0 CoatBaseModel(double coatIor)
    {
        double nc = System.Math.Max(coatIor, 1.0001);
        var t = new ConductorTables_LIGHTING_SIMULATION_0();
        t.Compute(roughness, new[] { refractiveIndexN.x / nc, refractiveIndexN.y / nc, refractiveIndexN.z / nc },
                  new[] { extinctionK.x / nc, extinctionK.y / nc, extinctionK.z / nc }, multipleScattering);
        return new ConductorCoatBase_LIGHTING_SIMULATION_0(t);
    }

    protected override ICoatBase_LIGHTING_SIMULATION_0 AirBaseModel() { return new ConductorCoatBase_LIGHTING_SIMULATION_0(_t); }

    protected override MaterialBase_LIGHTING_SIMULATION_0 CreateUnderCoatVariant(double coatIor)
    {
        float nc = Mathf.Max((float)coatIor, 1.0001f);
        var copy = Instantiate(this);
        copy.hideFlags = HideFlags.HideAndDontSave;
        copy.ClearCapabilities();
        copy.refractiveIndexN = refractiveIndexN / nc;
        copy.extinctionK = extinctionK / nc;
        copy.MarkChanged();
        return copy;
    }

    protected override void Recalculate()
    {
        if (_t == null) _t = new ConductorTables_LIGHTING_SIMULATION_0();
        double[] n = { refractiveIndexN.x, refractiveIndexN.y, refractiveIndexN.z };
        double[] k = { extinctionK.x, extinctionK.y, extinctionK.z };
        _t.Compute(roughness, n, k, multipleScattering);

        status = "OK";
        for (int c = 0; c < 3; c++)
        {
            if (n[c] <= 0.0 || k[c] < 0.0) status = "n must be > 0 and k >= 0 in every channel.";
            else if (k[c] < 0.5) status = "k below 0.5 in a channel: that is not a metal (use a Dielectric material).";
        }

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
        RecalculateLayers();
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
        if (AnisotropyActive && _aniso != null)   // anisotropic: E1 average, Kulla-Conty colors, 2D E1 (slots 18-25; 26-33 the same)
        {
            g.e1Avg = (float)_aniso.E1Avg;
            g.msColor = new Vector3((float)_anisoMs[0], (float)_anisoMs[1], (float)_anisoMs[2]);
            for (int j = 0; j < AnisoTables_LIGHTING_SIMULATION_0.Rows; j++)
                for (int k = 0; k < TableSize; k++)
                {
                    tables[tableOffset + (SlotAnisoE1 + j) * TableSize + k] = (float)_aniso.E1[j][k];
                    tables[tableOffset + (SlotAnisoEs + j) * TableSize + k] = (float)_aniso.Es[j][k];
                }
        }
    }
}
