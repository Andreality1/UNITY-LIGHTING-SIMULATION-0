using UnityEngine;

// Archetype 0 - DIELECTRIC: plaster, chalk, matte wood, stone, painted walls.
// Create one with right-click in the Project panel > Create > Lighting Simulation > Dielectric Material.
//
// How the light behaves (same model in Material_LIGHTING_SIMULATION_0.hlsl and MaterialMath_LIGHTING_SIMULATION_0.cs):
//   Surface boundary: Fresnel reflection from the index of refraction (F0 = 0.04 at n = 1.5, up to 100 % at grazing),
//     spread by the roughness (GGX microfacets: tight highlight or broad sheen), with the light that bounces between
//     microfacets kept (Kulla-Conty). Colorless.
//   Inside: the light that crosses the boundary scatters in all directions and comes back out (diffuse, colored by the
//     body albedo). Light the boundary reflects back inside scatters again. Diffuse Roughness > 0 gives the flatter,
//     back-scattering look of powdery surfaces (EON model). Energy is kept: see White Furnace in the results.
[CreateAssetMenu(menuName = "Lighting Simulation/Dielectric Material", fileName = "Dielectric_New", order = 0)]
public class MaterialDielectric_LIGHTING_SIMULATION_0 : MaterialBase_LIGHTING_SIMULATION_0
{
    public enum FresnelModel { Schlick = 0, Exact = 1 }
    public enum AlbedoMeaning { ObservedDiffuse = 0, Body = 1 }

    [Header("Dielectric")]
    [Tooltip("Observed Diffuse: Albedo is the diffuse reflectance you would measure (light straight on, specular part excluded); the body albedo is solved from it. Body: Albedo is the inside scattering albedo itself (the observed color comes out lower and more saturated).")]
    [SerializeField] private AlbedoMeaning albedoMeaning = AlbedoMeaning.ObservedDiffuse;
    [Tooltip("Linear reflectance per channel (0.80 = 80 %), not a display color.")]
    [SerializeField] private Color albedo = new Color(0.80f, 0.80f, 0.80f, 1.0f);
    [Tooltip("Specular roughness of the surface boundary. Low = tight highlight, high = broad sheen. GGX alpha = roughness^2 (min 0.02).")]
    [SerializeField, Range(0.0f, 1.0f)] private float roughness = 0.5f;
    [Tooltip("Index of refraction. F0 = ((n - 1) / (n + 1))^2: n = 1.5 gives 4 % at normal view.")]
    [SerializeField, Range(1.01f, 2.5f)] private float ior = 1.5f;
    [Tooltip("Roughness of the inside scattering (EON). 0 = Lambert. Higher = flatter look with back-scattering, as on chalk or plaster.")]
    [SerializeField, Range(0.0f, 1.0f)] private float diffuseRoughness = 0.0f;
    [Tooltip("Exact: full Fresnel equations for unpolarized light. Schlick: the common approximation (compare both in the Fresnel table).")]
    [SerializeField] private FresnelModel fresnelModel = FresnelModel.Exact;
    [Tooltip("Keep the light that bounces between microfacets as specular reflection (Kulla-Conty). Off: that light goes into the diffuse part instead. Energy is kept either way.")]
    [SerializeField] private bool multipleScattering = true;

    [Header("Results (calculated - edits are ignored)")]
    [SerializeField] private string status;
    [Tooltip("Specular reflectance at normal view (smooth surface).")]
    [SerializeField] private float f0Pct;
    [Tooltip("Fresnel reflectance averaged over light from all directions (cosine weighted).")]
    [SerializeField] private float fresnelHemisphericalPct;
    [Tooltip("Share of the inside light that the boundary sends back inside.")]
    [SerializeField] private float internalReflectancePct;
    [Tooltip("Albedo used by the renderer for the inside scattering.")]
    [SerializeField] private Color bodyAlbedo;
    [Tooltip("Diffuse reflectance for light arriving straight on (specular part excluded). Equals Albedo in Observed Diffuse mode.")]
    [SerializeField] private Color diffuseReflectanceStraightOn;
    [Tooltip("Specular reflectance (Fresnel + roughness + multiple scattering) by viewing angle.")]
    [SerializeField] private string[] specularReflectance;
    [Tooltip("Total reflectance with a white body (albedo 1): 100 % = no energy lost or created.")]
    [SerializeField] private string[] whiteFurnace;
    [Tooltip("Fresnel reflectance of a smooth surface by angle: exact equations vs Schlick.")]
    [SerializeField] private string[] fresnelTable;

    [System.NonSerialized] private DielectricTables_LIGHTING_SIMULATION_0 _t;

    private static readonly float[] ResultAngles = { 0, 30, 45, 60, 75, 85 };
    private static readonly float[] FresnelAngles = { 0, 15, 30, 45, 60, 70, 75, 80, 85, 89 };

    public override int Archetype => 0;   // LS_MAT_DIELECTRIC
    public float Roughness => roughness;
    public float Ior => ior;
    public float DiffuseRoughness => diffuseRoughness;
    public bool ExactFresnel => fresnelModel == FresnelModel.Exact;
    public bool MultipleScattering => multipleScattering;
    public Color Albedo => albedo;
    public bool AlbedoIsObserved => albedoMeaning == AlbedoMeaning.ObservedDiffuse;
    public Color BodyAlbedo { get { EnsureComputed(); return bodyAlbedo; } }
    // The precomputed data the GPU receives (same object), for the validation and other C# checks
    public DielectricTables_LIGHTING_SIMULATION_0 Tables { get { EnsureComputed(); return _t; } }

    // A copy with another roughness, for the renderer's roughness sweep (not saved).
    public MaterialDielectric_LIGHTING_SIMULATION_0 CreateRoughnessVariant(float newRoughness)
    {
        var copy = Instantiate(this);
        copy.name = name + " roughness " + newRoughness.ToString("F2");
        copy.hideFlags = HideFlags.HideAndDontSave;
        copy.roughness = Mathf.Clamp01(newRoughness);
        copy.MarkChanged();
        return copy;
    }

    // The material used when a slot is empty (not saved)
    public static MaterialDielectric_LIGHTING_SIMULATION_0 CreateDefault()
    {
        var m = CreateInstance<MaterialDielectric_LIGHTING_SIMULATION_0>();
        m.name = "Default dielectric (slot empty)";
        m.hideFlags = HideFlags.HideAndDontSave;
        return m;
    }

    // ------------------------------------------------------------------ clearcoat support
    [System.NonSerialized] private double[][] _coatTables;   // a coat layer: table slots 2-5 = energy tables (white base, then R, G, B)

    // The coat of a coated material, as a hidden material of its own: only its highlight is used (GGX + exact Fresnel +
    // Kulla-Conty with the coat's index and roughness). energyTables = the coat's energy tables for slots 2 to 5. Not saved.
    public static MaterialDielectric_LIGHTING_SIMULATION_0 CreateCoatLayer(string layerName, float coatRoughness, float coatIor, double[][] energyTables)
    {
        var m = CreateInstance<MaterialDielectric_LIGHTING_SIMULATION_0>();
        m.name = layerName;
        m.hideFlags = HideFlags.HideAndDontSave;
        m.albedoMeaning = AlbedoMeaning.Body;
        m.albedo = Color.black;
        m.roughness = Mathf.Clamp01(coatRoughness);
        m.ior = Mathf.Max(coatIor, 1.0001f);
        m.diffuseRoughness = 0.0f;
        m.fresnelModel = FresnelModel.Exact;
        m.multipleScattering = true;
        m._coatTables = new double[energyTables.Length][];
        for (int i = 0; i < energyTables.Length; i++) m._coatTables[i] = (double[])energyTables[i].Clone();
        m.MarkChanged();
        return m;
    }

    public override bool SupportsClearcoat => true;
    public override bool SupportsSheen => true;
    public override bool SupportsAnisotropy => true;
    public override bool SupportsThinFilm => true;
    public override bool SupportsStack => true;
    protected override double FilmSubstrateIor => System.Math.Max(ior, 1.0001f);

    [System.NonSerialized] private AnisoTables_LIGHTING_SIMULATION_0 _aniso;   // grain: 2D energy tables
    [System.NonSerialized] private FilmCoupling_LIGHTING_SIMULATION_0 _film;   // film: body coupling over the thickness
    [System.NonSerialized] private float[] _stackTable;                         // a stack's table, built once and shared with the base
    protected override float[] BuildFilmTable(double nf, double dMax) { return ThinFilm.stack && _stackTable != null ? _stackTable : base.BuildFilmTable(nf, dMax); }

    private void RecalculateLayers()
    {
        if (AnisotropyActive)
        {
            if (_aniso == null) _aniso = new AnisoTables_LIGHTING_SIMULATION_0();
            _aniso.ComputeDielectric(roughness, AnisoMath_LIGHTING_SIMULATION_0.Aspect(Anisotropy.amount), ior, fresnelModel == FresnelModel.Exact, multipleScattering);
        }
        if (ThinFilmActive)
        {
            if (_film == null) _film = new FilmCoupling_LIGHTING_SIMULATION_0();
            _stackTable = ThinFilm.stack ? BuildStackTable(FilmMaxThickness) : null;
            _film.StackTable = _stackTable;
            _film.Compute(_t, Mathf.Max(ThinFilm.ior, 1.0f), FilmMaxThickness);
        }
        else _stackTable = null;
    }

    protected override void AddAnisotropyResults(System.Collections.Generic.List<string> lines)
    {
        lines.Add(string.Format("Anisotropy: roughness alpha along the grain {0:F4}, across it {1:F4}", _aniso.AlphaX, _aniso.AlphaY));
    }

    // Under a coat the boundary is coat -> body: its index is the body's index over the coat's (at least 1.01: when the
    // body's index is at or below the coat's, its own reflection practically vanishes, as varnish hides wood's gloss).
    private double IorUnderCoat(double coatIor) { return System.Math.Max(ior / System.Math.Max(coatIor, 1.0001), 1.01); }

    protected override ICoatBase_LIGHTING_SIMULATION_0 CoatBaseModel(double coatIor)
    {
        var t = new DielectricTables_LIGHTING_SIMULATION_0();
        t.Compute(roughness, IorUnderCoat(coatIor), fresnelModel == FresnelModel.Exact, multipleScattering, diffuseRoughness);
        return new DielectricCoatBase_LIGHTING_SIMULATION_0(t, bodyAlbedo.r, bodyAlbedo.g, bodyAlbedo.b);
    }

    protected override ICoatBase_LIGHTING_SIMULATION_0 AirBaseModel()
    {
        return new DielectricCoatBase_LIGHTING_SIMULATION_0(_t, bodyAlbedo.r, bodyAlbedo.g, bodyAlbedo.b);
    }

    // The same body (its body albedo, not re-solved) with the coat's index as its outside. Not saved.
    protected override MaterialBase_LIGHTING_SIMULATION_0 CreateUnderCoatVariant(double coatIor)
    {
        var copy = Instantiate(this);
        copy.hideFlags = HideFlags.HideAndDontSave;
        copy.ClearCapabilities();
        copy.albedoMeaning = AlbedoMeaning.Body;
        copy.albedo = bodyAlbedo;
        copy.ior = (float)IorUnderCoat(coatIor);
        copy.MarkChanged();
        return copy;
    }

    protected override void Recalculate()
    {
        if (_t == null) _t = new DielectricTables_LIGHTING_SIMULATION_0();
        bool exact = fresnelModel == FresnelModel.Exact;
        _t.Compute(roughness, ior, exact, multipleScattering, diffuseRoughness);

        // body albedo
        status = "OK";
        Color body = albedo;
        if (albedoMeaning == AlbedoMeaning.ObservedDiffuse)
        {
            for (int c = 0; c < 3; c++)
            {
                double maxObserved;
                double rho = _t.SolveBodyAlbedo(albedo[c], out maxObserved);
                if (rho < 0.0)
                {
                    rho = 1.0;
                    status = string.Format("Albedo too high: with this IOR and roughness the diffuse reflectance can be at most {0:F3}. Using body albedo 1.", maxObserved);
                }
                body[c] = (float)rho;
            }
        }
        body.a = 1.0f;
        bodyAlbedo = body;
        diffuseReflectanceStraightOn = new Color((float)_t.DiffuseAlbedo(1.0, body.r), (float)_t.DiffuseAlbedo(1.0, body.g), (float)_t.DiffuseAlbedo(1.0, body.b), 1.0f);

        // validation numbers
        f0Pct = (float)(MaterialMath_LIGHTING_SIMULATION_0.F0FromIor(ior) * 100.0);
        fresnelHemisphericalPct = (float)(_t.FresnelAvg * 100.0);
        internalReflectancePct = (float)(_t.FInt * 100.0);
        specularReflectance = new string[ResultAngles.Length];
        whiteFurnace = new string[ResultAngles.Length];
        for (int i = 0; i < ResultAngles.Length; i++)
        {
            double mu = Mathf.Cos(ResultAngles[i] * Mathf.Deg2Rad);
            double es = _t.SpecularAlbedoAt(mu);
            double dw = _t.DiffuseAlbedo(mu, 1.0);
            specularReflectance[i] = string.Format("{0,2:F0} deg from the normal: {1,6:F2} %", ResultAngles[i], es * 100.0);
            whiteFurnace[i] = string.Format("{0,2:F0} deg: {1,7:F2} %  (specular {2:F2} + diffuse {3:F2})", ResultAngles[i], (es + dw) * 100.0, es * 100.0, dw * 100.0);
        }
        double f0 = MaterialMath_LIGHTING_SIMULATION_0.F0FromIor(ior);
        fresnelTable = new string[FresnelAngles.Length];
        for (int i = 0; i < FresnelAngles.Length; i++)
        {
            double c = Mathf.Cos(FresnelAngles[i] * Mathf.Deg2Rad);
            fresnelTable[i] = string.Format("{0,2:F0} deg from the normal:  exact {1,6:F2} %   Schlick {2,6:F2} %", FresnelAngles[i],
                                            MaterialMath_LIGHTING_SIMULATION_0.FresnelExact(c, ior) * 100.0, MaterialMath_LIGHTING_SIMULATION_0.FresnelSchlick(c, f0) * 100.0);
        }
        RecalculateLayers();
    }

    protected override void FillGpu(ref Gpu g, float[] tables, int tableOffset)
    {
        g.albedo = new Vector3(bodyAlbedo.r, bodyAlbedo.g, bodyAlbedo.b);
        g.roughness = Mathf.Clamp01(roughness);
        g.ior = Mathf.Max(ior, 1.0001f);
        g.diffuseRoughness = Mathf.Clamp01(diffuseRoughness);
        g.fresnelExact = fresnelModel == FresnelModel.Exact ? 1.0f : 0.0f;
        g.msScale = (float)_t.MsScale;
        g.e1Avg = (float)_t.E1Avg;
        g.fInt = (float)_t.FInt;
        g.invEta2 = (float)_t.InvEta2;
        for (int k = 0; k < TableSize; k++)
        {
            tables[tableOffset + k] = (float)_t.E1[k];
            tables[tableOffset + TableSize + k] = (float)_t.Es[k];
            tables[tableOffset + 2 * TableSize + k] = (float)(_coatTables != null ? _coatTables[0][k] : _t.Cn[k]);
            if (_coatTables != null)
                for (int s = 1; s < _coatTables.Length && s + 2 < TablesPerMaterial; s++)
                    tables[tableOffset + (s + 2) * TableSize + k] = (float)_coatTables[s][k];
        }
        if (AnisotropyActive && _aniso != null)
        {
            g.msScale = (float)_aniso.MsScale;
            g.e1Avg = (float)_aniso.E1Avg;
            g.fInt = (float)_aniso.FInt;
            for (int j = 0; j < AnisoTables_LIGHTING_SIMULATION_0.Rows; j++)
                for (int k = 0; k < TableSize; k++)
                {
                    tables[tableOffset + (SlotAnisoE1 + j) * TableSize + k] = (float)_aniso.E1[j][k];
                    tables[tableOffset + (SlotAnisoEs + j) * TableSize + k] = (float)_aniso.Es[j][k];
                }
        }
        if (ThinFilmActive && _film != null)
            for (int c = 0; c < 3; c++)
                for (int p = 0; p < FilmCoupling_LIGHTING_SIMULATION_0.Points; p++)
                    tables[tableOffset + SlotFilm * TableSize + c * FilmCoupling_LIGHTING_SIMULATION_0.Points + p] = (float)_film.EsAvg[c][p];
    }
}
