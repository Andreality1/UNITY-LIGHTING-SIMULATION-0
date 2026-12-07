using System;
using UnityEngine;

// Archetype 2 - TRANSMISSIVE: glass, water, ice.
// Create one with right-click in the Project panel > Create > Lighting Simulation > Transmissive Material.
//
// How the light behaves (same model in Material_LIGHTING_SIMULATION_0.hlsl, in the path loop of
// CompuLight_LIGHTING_SIMULATION_0.compute, and in MaterialMath_LIGHTING_SIMULATION_0.cs):
//   The surface is smooth. At every crossing the light is either reflected or refracted (Snell's law), with the exact
//   Fresnel probability; from inside, light beyond the critical angle is totally reflected. Inside the body the light is
//   absorbed as exp(-absorption x distance), per color, where absorption = -ln(transmittance of 1 cm).
//   Not built yet: frosted (rough) surfaces, a per-color index (dispersion, gems), bubbles or frost inside ice.
[CreateAssetMenu(menuName = "Lighting Simulation/Transmissive Material", fileName = "Transmissive_New", order = 2)]
public class MaterialTransmissive_LIGHTING_SIMULATION_0 : MaterialBase_LIGHTING_SIMULATION_0
{
    [Header("Transmissive (smooth surface)")]
    [Tooltip("Index of refraction, one value for the whole path. Water 1.333, ice 1.31, glass about 1.52, diamond 2.42. Air is 1.")]
    [SerializeField, Range(1.0f, 2.5f)] private float indexN = 1.52f;
    [Tooltip("Share of the light that gets through 1 cm of the body, per color (1 scene unit = 1 cm). Surface reflections are not included. Clear glass and water are close to 1.")]
    [SerializeField] private Color slabTransmittance = new Color(0.99f, 0.99f, 0.99f, 1.0f);

    [Header("Results (calculated - edits are ignored)")]
    [SerializeField] private string status;
    [Tooltip("Surface reflectance at normal incidence: F0 = ((n - 1) / (n + 1))^2.")]
    [SerializeField] private float f0Pct;
    [Tooltip("From inside the body, light hitting the surface beyond this angle from the normal is totally reflected.")]
    [SerializeField] private float criticalAngleDeg;
    [Tooltip("Absorption per cm, per color: -ln(transmittance of 1 cm). This is what the GPU uses.")]
    [SerializeField] private Vector3 absorptionPerCm;
    [Tooltip("Surface reflectance and transmittance by angle from the normal, for light arriving from outside.")]
    [SerializeField] private string[] surfaceByAngle;
    [Tooltip("Light straight through a flat slab of this material, both surfaces and all internal reflections included.")]
    [SerializeField] private string[] slabByThickness;

    private static readonly float[] Angles = { 0, 30, 45, 60, 75, 85 };
    private static readonly float[] ThicknessCm = { 1, 3, 10, 100 };

    public override int Archetype => 2;   // LS_MAT_TRANSMISSIVE
    public float IndexN => indexN;
    public Color SlabTransmittance => slabTransmittance;
    public Vector3 Absorption { get { EnsureComputed(); return absorptionPerCm; } }
    public string Status { get { EnsureComputed(); return status; } }

    protected override void Recalculate()
    {
        double n = Math.Max(indexN, 1.0);
        status = "OK";
        double[] T = { slabTransmittance.r, slabTransmittance.g, slabTransmittance.b };
        var a = new double[3];
        for (int c = 0; c < 3; c++)
        {
            if (T[c] <= 0.0 || T[c] > 1.0) status = "Transmittance must be above 0 and at most 1 in every color.";
            a[c] = -Math.Log(Math.Min(Math.Max(T[c], 1e-6), 1.0));
        }
        absorptionPerCm = new Vector3((float)a[0], (float)a[1], (float)a[2]);

        double r0 = MaterialMath_LIGHTING_SIMULATION_0.F0FromIor(n);
        f0Pct = (float)(r0 * 100.0);
        criticalAngleDeg = n > 1.0 ? (float)(Math.Asin(1.0 / n) * 180.0 / Math.PI) : 90.0f;

        surfaceByAngle = new string[Angles.Length];
        for (int i = 0; i < Angles.Length; i++)
        {
            double R = MaterialMath_LIGHTING_SIMULATION_0.FresnelExact(Math.Cos(Angles[i] * Math.PI / 180.0), n);
            surfaceByAngle[i] = string.Format("{0,2:F0} deg: reflected {1,6:F2} %   transmitted {2,6:F2} %", Angles[i], R * 100.0, (1.0 - R) * 100.0);
        }
        slabByThickness = new string[ThicknessCm.Length];
        for (int i = 0; i < ThicknessCm.Length; i++)
        {
            var through = new double[3];
            for (int c = 0; c < 3; c++)
            {
                double reflected;
                MaterialMath_LIGHTING_SIMULATION_0.Slab(r0, Math.Exp(-a[c] * ThicknessCm[i]), out reflected, out through[c]);
            }
            slabByThickness[i] = string.Format("{0,3:F0} cm: through R {1,6:F2} %  G {2,6:F2} %  B {3,6:F2} %",
                                               ThicknessCm[i], through[0] * 100.0, through[1] * 100.0, through[2] * 100.0);
        }
    }

    protected override void FillGpu(ref Gpu g, float[] tables, int tableOffset)
    {
        double n = Math.Max(indexN, 1.0);
        g.ior = (float)n;
        g.fresnelExact = 1.0f;
        g.absorption = absorptionPerCm;
        for (int i = 0; i < TableSize; i++)
        {
            double mu = MaterialMath_LIGHTING_SIMULATION_0.TableMu(i);
            tables[tableOffset + i] = 1.0f;                                                                       // E1: not used
            tables[tableOffset + TableSize + i] = (float)MaterialMath_LIGHTING_SIMULATION_0.FresnelExact(mu, n);  // surface reflectance (data view)
            tables[tableOffset + 2 * TableSize + i] = 1.0f;                                                       // Cn: not used
        }
    }
}
