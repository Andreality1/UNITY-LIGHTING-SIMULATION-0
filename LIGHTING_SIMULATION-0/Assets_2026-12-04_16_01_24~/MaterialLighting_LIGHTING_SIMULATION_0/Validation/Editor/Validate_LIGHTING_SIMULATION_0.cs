using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using MM = MaterialMath_LIGHTING_SIMULATION_0;
using DT = DielectricTables_LIGHTING_SIMULATION_0;
using MD = MaterialDielectric_LIGHTING_SIMULATION_0;
using ML = MainLight_LIGHTING_SIMULATION_0;
using MB = MaterialBase_LIGHTING_SIMULATION_0;
using MC = MaterialConductor_LIGHTING_SIMULATION_0;
using MT = MaterialTransmissive_LIGHTING_SIMULATION_0;
using CT = ConductorTables_LIGHTING_SIMULATION_0;

// Validate_LIGHTING_SIMULATION_0: accuracy validation of the material lighting simulation (editor only, not in builds).
//   Menu:         Lighting Simulation > Run Accuracy Validation   (about a minute)
//   Command line: Unity.exe -batchmode -projectPath <project> -executeMethod Validate_LIGHTING_SIMULATION_0.RunBatch -logFile <log>
//   Output:       ValidationReport_LIGHTING_SIMULATION_0.txt in the Validation folder, and a summary in the Console.
//
// It drives the real renderer (MainLight_LIGHTING_SIMULATION_0 + CompuLight_LIGHTING_SIMULATION_0.compute + the material
// assets) on small test scenes and compares the GPU result, pixel by pixel, with references computed in C# (double precision).
//   A. Material math in C#: energy, integration, table interpolation, reciprocity, Fresnel, albedo inversion.
//   B. GPU vs C#, deterministic views of a sphere: camera rays and hits (normals), Fresnel, specular reflectance table.
//   C. GPU path tracer vs C#: white furnace, colored furnace, direct light from the sphere light (light sampling + MIS).
//   D. Convergence (no bias: the error keeps falling as 1 / sqrt(samples)) and the light kept by each bounce limit.
//   F. Conductors (metals): Fresnel vs complex Snell's law, energy, reciprocity, and the GPU vs C# for metal spheres and light.
//   G. Transmissive (glass, water, ice): Snell's law, slab energy, a clear-glass furnace, refraction + absorption vs exact values,
//      frosted (G6), scattering (G7, G8), inclusions (G9, G10), ripples (G11, G12), dispersion (G13 to G15).
//   Separate entry: Lighting Simulation > Render Transmissive Preview (or -executeMethod Validate_LIGHTING_SIMULATION_0.PreviewBatch).
//   E. What is not covered: the limits of the model itself.
public static class Validate_LIGHTING_SIMULATION_0
{
    private const float MmToUnit = 0.1f;
    private static readonly string[] Presets =
        { "Dielectric_Plaster", "Dielectric_Chalk", "Dielectric_MatteWood", "Dielectric_Stone", "Dielectric_PaintedWall" };
    private static readonly MethodInfo RenderMethod = typeof(ML).GetMethod("OnRenderImage", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo AccumField = typeof(ML).GetField("_accum", BindingFlags.NonPublic | BindingFlags.Instance);

    // test sphere: 10 mm radius at the origin, seen straight on (scene units: 1 = 10 mm)
    private static readonly Vector3 SphereCenter = Vector3.zero;
    private const float SphereRadius = 1.0f;
    private static readonly Vector3 SphereCam = new Vector3(0.0f, 0.0f, -4.0f);
    private const float SphereFov = 35.0f;
    private const int SphereRes = 96;

    private static StringBuilder _r;
    private static int _pass, _fail;
    private static bool _flipY;   // row order of the GPU readback (found in B1)
    private static ComputeShader _shader;

    // ------------------------------------------------------------------ entry points
    [MenuItem("Lighting Simulation/Run Accuracy Validation")]
    public static void RunMenu()
    {
        string path = Run();
        var report = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
        if (report != null) { Selection.activeObject = report; EditorGUIUtility.PingObject(report); }
    }

    public static void RunBatch()
    {
        int code = 3;
        try { Run(); code = _fail == 0 ? 0 : 2; }
        catch (Exception e) { Debug.LogException(e); }
        EditorApplication.Exit(code);
    }

    [MenuItem("Lighting Simulation/Render Transmissive Preview")]
    public static void PreviewMenu()
    {
        string path = RenderTransmissivePreview();
        var image = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (image != null) { Selection.activeObject = image; EditorGUIUtility.PingObject(image); }
    }

    public static void PreviewBatch()
    {
        int code = 3;
        try { RenderTransmissivePreview(); code = 0; }
        catch (Exception e) { Debug.LogException(e); }
        EditorApplication.Exit(code);
    }

    // Every transmissive preset, in the order of TransmissivePresets (left to right), on a plain ground, lit by the sphere
    // light, rendered by the real viewer. Spheres 2 cm across, 32 bounces, 512 samples per pixel.
    // Writes TransmissivePreview_LIGHTING_SIMULATION_0.png.
    public static string RenderTransmissivePreview()
    {
        _shader = Find<ComputeShader>("CompuLight_LIGHTING_SIMULATION_0");
        var preview = new List<MT>();
        foreach (string p in TransmissivePresets) preview.Add(Find<MT>(p));
        if (_shader == null || preview.Contains(null))
            throw new Exception("compute shader or material assets not found");
        string path = ReportFolder() + "/TransmissivePreview_LIGHTING_SIMULATION_0.png";
        using (var rig = new Rig(960, 300, new Vector3(0.0f, 4.5f, -6.3f), Quaternion.LookRotation(new Vector3(0.0f, -3.5f, 14.3f)), 30.0f))
        {
            rig.Set(so =>
            {
                Base(so, null);   // plain default floor: no preset, no checker
                so.FindProperty("layout").enumValueIndex = 0;   // Row
                SerializedProperty rows = so.FindProperty("rowMaterials");
                rows.arraySize = preview.Count;
                for (int i = 0; i < preview.Count; i++) rows.GetArrayElementAtIndex(i).objectReferenceValue = preview[i];
                so.FindProperty("rowCenterXZMM").vector2Value = new Vector2(0.0f, 80.0f);
                so.FindProperty("rowSphereRadiusMM").floatValue = 10.0f;
                so.FindProperty("rowGapMM").floatValue = 4.0f;
                so.FindProperty("groundEnabled").boolValue = true;
                so.FindProperty("groundHeightMM").floatValue = 0.0f;
                so.FindProperty("lightEnabled").boolValue = true;
                so.FindProperty("lightPositionMM").vector3Value = new Vector3(-60.0f, 250.0f, 40.0f);
                so.FindProperty("lightRadiusMM").floatValue = 30.0f;
                so.FindProperty("lightColor").colorValue = Color.white;
                so.FindProperty("lightRadiance").floatValue = 100.0f;
                so.FindProperty("skyIntensity").floatValue = 0.5f;
                so.FindProperty("toneMapping").enumValueIndex = 0;   // ACES, as in the viewer
                Samples(so, 4, 32);
            });
            rig.Frames(128);
            File.WriteAllBytes(path, rig.ReadDisplayPng());
        }
        AssetDatabase.ImportAsset(path);
        return path;
    }

    public static string Run()
    {
        _r = new StringBuilder();
        _pass = 0; _fail = 0; _flipY = false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Line("LIGHTING_SIMULATION_0 - accuracy validation of the material lighting simulation");
        Line("Date " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + ", Unity " + Application.unityVersion + ", GPU " + SystemInfo.graphicsDeviceName + " (" + SystemInfo.graphicsDeviceType + ")");
        Line("PASS / FAIL = a check with a tolerance. INFO = a number worth knowing, no tolerance. Reflectance 1 = 100 %.");

        _shader = Find<ComputeShader>("CompuLight_LIGHTING_SIMULATION_0");
        var mats = new Dictionary<string, MD>();
        foreach (string p in Presets) mats[p] = Find<MD>(p);
        MD groundLight = Find<MD>("Dielectric_Ground_Light");
        MD groundDark = Find<MD>("Dielectric_Ground_Dark");
        bool missing = _shader == null || groundLight == null || groundDark == null;
        foreach (var kv in mats) missing |= kv.Value == null;
        if (missing)
        {
            _fail++;
            Line("ERROR: CompuLight_LIGHTING_SIMULATION_0.compute or a Dielectric_*.asset was not found.");
        }
        else
        {
            Block("A. Material math (C#, double precision)", () => SectionA(mats));
            Block("B. GPU vs C#: deterministic views of a sphere", () => SectionB(mats["Dielectric_Chalk"], groundLight));
            Block("C. GPU path tracer vs C# reference", () => SectionC(mats, groundLight));
            Block("D. Convergence and bounce limit", () => SectionD(mats, groundLight, groundDark));
            Block("F. Conductors (metals)", () => SectionF(groundLight));
            Block("G. Transmissive (glass, water, ice)", () => SectionG(groundLight));
        }
        SectionE();
        Line();
        Line(string.Format("RESULT: {0} passed, {1} failed ({2:F0} s)", _pass, _fail, watch.Elapsed.TotalSeconds));

        string path = ReportFolder() + "/ValidationReport_LIGHTING_SIMULATION_0.txt";
        File.WriteAllText(path, _r.ToString());
        AssetDatabase.ImportAsset(path);
        Debug.Log(string.Format("Lighting simulation validation: {0} passed, {1} failed. Report: {2}\n\n{3}", _pass, _fail, path, _r));
        return path;
    }

    // ------------------------------------------------------------------ A. material math
    private static void SectionA(Dictionary<string, MD> mats)
    {
        double worst = 0.0;
        foreach (double r in new[] { 0.5, 1.0 })
            foreach (double mo in new[] { 1.0, 0.6, 0.1, 0.02 })
                foreach (double mi in new[] { 0.9, 0.4, 0.05 })
                {
                    double closed = MM.EonAzimuthal(mo, mi, r);
                    worst = Math.Max(worst, Math.Abs(closed - EonAzimuthalDirect(mo, mi, r, 20000)) / closed);
                }
        Check("A1a closed-form azimuthal integral of the rough diffuse body (used by A1b and the tables)", worst < 1e-6,
              string.Format("largest relative difference to direct integration {0:E1}", worst));

        worst = 0.0;
        foreach (double r in new[] { 0.25, 0.5, 1.0 })
            foreach (double mu in new[] { 1.0, 0.7, 0.3, 0.1, 0.02, 0.005 })
                worst = Math.Max(worst, Math.Abs(EonAlbedo1D(mu, r, 16384) - 1.0));
        Check("A1b rough diffuse body (EON) keeps all the light", worst < 1e-5,
              string.Format("a white body reflects 100 % within {0:E1} (diffuse roughness 0.25-1, view 0-89.7 deg)", worst));

        worst = 0.0;
        foreach (double rough in new[] { 0.1, 0.5, 1.0 })
            foreach (double mu in new[] { 1.0, 0.5, 0.1 })
                worst = Math.Max(worst, Math.Abs(MM.SpecularAlbedo(mu, rough, 1.5, true, true, 64) - MM.SpecularAlbedo(mu, rough, 1.5, true, true, 512)));
        Check("A2 specular reflectance integration (64x64 vs 512x512 samples)", worst < 5e-4, string.Format("largest difference {0:F6}", worst));

        worst = 0.0;
        string where = "";
        foreach (var kv in mats)
        {
            DT t = kv.Value.Tables;
            for (int k = 0; k < MM.TableSize - 1; k++)
            {
                double mu = (k + 0.5) / (MM.TableSize - 1);
                double direct = MM.SpecularAlbedo(mu, t.Roughness, t.Ior, t.Exact, true, 64)
                              + t.MsScale * (1.0 - MM.SpecularAlbedo(mu, t.Roughness, t.Ior, t.Exact, false, 64));
                double err = Math.Abs(t.SpecularAlbedoAt(mu) - direct);
                if (err > worst) { worst = err; where = kv.Key + " at " + Deg(mu) + " deg"; }
            }
        }
        Check("A3 specular table (32 entries, linear interpolation)", worst < 5e-3, string.Format("largest error {0:F5} ({1})", worst, where));

        double lo = 9.0, hi = -9.0;
        string loAt = "", hiAt = "";
        foreach (double rough in new[] { 0.05, 0.3, 0.6, 1.0 })
            foreach (double ior in new[] { 1.3, 1.5, 2.0 })
                foreach (double dr in new[] { 0.0, 0.5, 1.0 })
                {
                    var t = new DT();
                    t.Compute(rough, ior, true, true, dr);
                    foreach (double mu in new[] { 1.0, 0.7, 0.3, 0.1, 0.05, 0.02 })
                    {
                        double e = t.SpecularAlbedoAt(mu) + t.DiffuseAlbedo(mu, 1.0);
                        string at = string.Format("roughness {0}, IOR {1}, diffuse roughness {2}, {3} deg", rough, ior, dr, Deg(mu));
                        if (e < lo) { lo = e; loAt = at; }
                        if (e > hi) { hi = e; hiAt = at; }
                    }
                }
        Check("A4 white furnace of the dielectric model over its parameter range", lo > 0.999 && hi < 1.001,
              string.Format("total reflectance of a white material {0:F2} % to {1:F2} % (lowest: {2}; highest: {3})", lo * 100.0, hi * 100.0, loAt, hiAt));

        var rng = new System.Random(12345);
        double worstRel = 0.0;
        foreach (var kv in mats)
        {
            DT t = kv.Value.Tables;
            double bf = t.BodyFactor(0.8);
            for (int i = 0; i < 4000; i++)
            {
                double vx, vy, vz, lx, ly, lz, s1, d1, s2, d2;
                RandomDir(rng, out vx, out vy, out vz);
                RandomDir(rng, out lx, out ly, out lz);
                t.Eval(vx, vy, vz, lx, ly, lz, out s1, out d1);
                t.Eval(lx, ly, lz, vx, vy, vz, out s2, out d2);
                double f1 = s1 + bf * d1, f2 = s2 + bf * d2;
                worstRel = Math.Max(worstRel, Math.Abs(f1 - f2) / Math.Max(Math.Max(f1, f2), 1e-30));
            }
        }
        Check("A5 reciprocity f(v, l) = f(l, v)", worstRel < 1e-9, string.Format("largest relative difference {0:E1} over 20000 random direction pairs", worstRel));

        var sb = new StringBuilder();
        foreach (var kv in mats)
        {
            double n = kv.Value.Tables.Ior, f0 = MM.F0FromIor(n), w = 0.0, at = 0.0;
            for (int i = 0; i < 900; i++)
            {
                double th = i * 0.1, c = Math.Cos(th * Math.PI / 180.0);
                double d = Math.Abs(MM.FresnelSchlick(c, f0) - MM.FresnelExact(c, n));
                if (d > w) { w = d; at = th; }
            }
            sb.AppendFormat("{0} {1:F2} % at {2:F0} deg; ", kv.Key.Replace("Dielectric_", ""), w * 100.0, at);
        }
        Info("A6 Schlick approximation vs exact Fresnel (presets use exact)", "largest difference: " + sb);

        worst = 0.0;
        foreach (var kv in mats)
        {
            MD m = kv.Value;
            if (!m.AlbedoIsObserved) continue;
            DT t = m.Tables;
            Color body = m.BodyAlbedo, target = m.Albedo;
            for (int c = 0; c < 3; c++) worst = Math.Max(worst, Math.Abs(t.DiffuseAlbedo(1.0, body[c]) - target[c]));
        }
        Check("A7 observed albedo -> body albedo -> observed albedo", worst < 1e-5, string.Format("largest round-trip error {0:E1}", worst));

        double nB = 1.5, thB = Math.Atan(nB), ci = Math.Cos(thB), st = Math.Sin(thB) / nB, ct = Math.Sqrt(1.0 - st * st);
        double rs = Math.Pow((ci - nB * ct) / (ci + nB * ct), 2.0), rp = Math.Pow((nB * ci - ct) / (nB * ci + ct), 2.0);
        double once = 0.5 * (rs + rp);
        Info("A8 polarization (not simulated)", string.Format("one reflection is exact ({0:F2} % at the Brewster angle {1:F1} deg, n = 1.5); two mirror reflections in a row: model {2:F2} %, real {3:F2} %. Only light reflected specularly twice or more is affected.",
             once * 100.0, thB * 180.0 / Math.PI, once * once * 100.0, 0.5 * (rs * rs + rp * rp) * 100.0));
        Info("A9 dispersion (not simulated for dielectrics; transmissive gems: G13 to G15)", string.Format("one index for all colors; n = 1.495 .. 1.505 across visible light would give F0 = {0:F3} .. {1:F3} % (model 4.000 %)",
             MM.F0FromIor(1.495) * 100.0, MM.F0FromIor(1.505) * 100.0));
    }

    // ------------------------------------------------------------------ B. deterministic GPU views
    private static void SectionB(MD chalk, MD ground)
    {
        DT t = chalk.Tables;
        using (var rig = SphereRig(chalk, ground, so => { Mode(so, 4); Samples(so, 16, 1); }))
        {
            rig.Frames(64);
            Vector4[] img = rig.Read();
            Func<double, Vector3, Vector3> normal = (mu, n) => n * 0.5f + new Vector3(0.5f, 0.5f, 0.5f);
            _flipY = false;
            Stats a = Compare(rig, img, 8, normal, 3, 0.4);
            _flipY = true;
            Stats b = Compare(rig, img, 8, normal, 3, 0.4);
            _flipY = b.Rms < a.Rms;
            Stats s = _flipY ? b : a;
            Check("B1 camera rays and sphere hits (normals view)", s.N > 1000 && s.MaxAbs < 0.01,
                  string.Format("{0} pixels, largest error {1:F5}, mean {2:F6} (normal components 0..1)", s.N, s.MaxAbs, s.MeanAbs));
        }
        using (var rig = SphereRig(chalk, ground, so => { Mode(so, 3); Samples(so, 16, 1); }))
        {
            rig.Frames(64);
            Stats s = Compare(rig, rig.Read(), 8, (mu, n) => Vec(MM.Fresnel(mu, t.Ior, t.Exact)), 1, 0.4);
            Check("B2 Fresnel reflectance at the view angle (GPU float vs C# double)", s.N > 1000 && s.MaxAbs < 3e-3,
                  string.Format("{0} pixels, largest error {1:F6}, mean {2:F7}", s.N, s.MaxAbs, s.MeanAbs));
        }
        using (var rig = SphereRig(chalk, ground, so => { Mode(so, 6); Samples(so, 16, 1); }))
        {
            rig.Frames(64);
            Stats s = Compare(rig, rig.Read(), 8, (mu, n) => Vec(t.SpecularAlbedoAt(mu)), 1, 0.4);
            Check("B3 specular reflectance table read on the GPU", s.N > 1000 && s.MaxAbs < 3e-3,
                  string.Format("{0} pixels, largest error {1:F6}, mean {2:F7}", s.N, s.MaxAbs, s.MeanAbs));
        }
    }

    // ------------------------------------------------------------------ C. path tracer
    private static void SectionC(Dictionary<string, MD> mats, MD groundLight)
    {
        WhiteFurnace(mats["Dielectric_Chalk"], groundLight, "Chalk (rough EON body)");
        WhiteFurnace(mats["Dielectric_Stone"], groundLight, "Stone");
        WhiteFurnace(groundLight, groundLight, "Ground_Light (Lambert body)");
        ColoredFurnace(mats["Dielectric_Chalk"], groundLight, "Chalk");
        ColoredFurnace(mats["Dielectric_MatteWood"], groundLight, "MatteWood (colored)");

        MD smooth = groundLight.CreateRoughnessVariant(0.1f);
        try
        {
            DirectLight(groundLight, "Ground_Light, roughness 0.5, Lambert body");
            DirectLight(smooth, "Ground_Light at roughness 0.1 (sharp highlight)");
            DirectLight(mats["Dielectric_Chalk"], "Chalk, roughness 0.95, rough EON body");
        }
        finally { UnityEngine.Object.DestroyImmediate(smooth); }
    }

    // Sphere in a uniform sky of radiance 1, body albedo forced to 1: each pixel = total reflectance of the material
    private static void WhiteFurnace(MD m, MD ground, string name)
    {
        DT t = m.Tables;
        double[] g = DiffuseTable(t);
        double bf = t.BodyFactor(1.0);
        using (var rig = SphereRig(m, ground, so => { Furnace(so, true); Samples(so, 32, 1); }))
        {
            rig.Frames(32);   // 1024 samples per pixel
            Stats s = Compare(rig, rig.Read(), 6, (mu, n) => Vec(t.SpecularAlbedoAt(mu) + bf * Lookup(g, mu)), 1, 0.0);
            Check("C1 white furnace, " + name, s.N > 1000 && Math.Abs(s.Bias) < Math.Max(1e-3, 4.0 * s.SE),
                  string.Format("{0} pixels at 1024 samples: GPU mean {1:F5}, model {2:F5}, difference {3:+0.00000;-0.00000} (noise {4:F5})",
                                s.N, s.MeanGpu, s.MeanExp, s.Bias, s.SE));
        }
    }

    // Same with the real body albedo: each pixel = specular + diffuse reflectance, per color
    private static void ColoredFurnace(MD m, MD ground, string name)
    {
        DT t = m.Tables;
        double[] g = DiffuseTable(t);
        Color body = m.BodyAlbedo;
        double[] bf = { t.BodyFactor(body.r), t.BodyFactor(body.g), t.BodyFactor(body.b) };
        using (var rig = SphereRig(m, ground, so => { Furnace(so, false); Samples(so, 32, 1); }))
        {
            rig.Frames(32);
            Vector4[] img = rig.Read();
            Stats s = Compare(rig, img, 6, (mu, n) =>
            {
                double es = t.SpecularAlbedoAt(mu), gg = Lookup(g, mu);
                return new Vector3((float)(es + bf[0] * gg), (float)(es + bf[1] * gg), (float)(es + bf[2] * gg));
            }, 3, 0.0);
            Check("C2 colored furnace, " + name, s.N > 1000 && Math.Abs(s.Bias) < Math.Max(1e-3, 4.0 * s.SE),
                  string.Format("{0} pixels x 3 colors at 1024 samples: GPU mean {1:F5}, model {2:F5}, difference {3:+0.00000;-0.00000} (noise {4:F5})",
                                s.N, s.MeanGpu, s.MeanExp, s.Bias, s.SE));
            Vector3 c = CenterMean(rig, img, 2);
            double es1 = t.SpecularAlbedoAt(1.0);
            Color a = m.Albedo;
            Info("   straight-on pixels, " + name, string.Format("GPU ({0:F4}, {1:F4}, {2:F4}) vs asset albedo + specular ({3:F4}, {4:F4}, {5:F4})",
                 c.x, c.y, c.z, a.r + es1, a.g + es1, a.b + es1));
        }
    }

    // Ground plane lit only by the sphere light (black sky), camera looking down at the light's reflection.
    // Reference: the light integrated over its cone in C# with 96 x 96 directions per point, 4 x 4 points per pixel.
    private static void DirectLight(MD m, string name)
    {
        const int W = 64, H = 64, S = 4, N = 96;
        var camPos = new Vector3(0.0f, 2.5f, -2.5f);
        Quaternion rot = Quaternion.LookRotation(new Vector3(0.0f, -2.5f, 2.5f));
        var lightC = new Vector3(0.0f, 2.5f, 2.5f);
        const float lightR = 0.3f, le = 100.0f;
        DT t = m.Tables;
        Color body = m.BodyAlbedo;
        double[] bf = { t.BodyFactor(body.r), t.BodyFactor(body.g), t.BodyFactor(body.b) };
        using (var rig = new Rig(W, H, camPos, rot, 40.0f))
        {
            rig.Set(so =>
            {
                Base(so, m);
                NoSpheres(so);
                so.FindProperty("groundEnabled").boolValue = true;
                so.FindProperty("groundHeightMM").floatValue = 0.0f;
                so.FindProperty("lightEnabled").boolValue = true;
                so.FindProperty("lightPositionMM").vector3Value = lightC / MmToUnit;
                so.FindProperty("lightRadiusMM").floatValue = lightR / MmToUnit;
                so.FindProperty("lightColor").colorValue = Color.white;
                so.FindProperty("lightRadiance").floatValue = le;
                so.FindProperty("skyIntensity").floatValue = 0.0f;
                Samples(so, 32, 1);
            });
            rig.Frames(128);   // 4096 samples per pixel
            Vector4[] img = rig.Read();
            var errs = new List<double>();
            double maxRel = 0.0;
            int pixels = 0;
            for (int py = 2; py < H; py += 6)
                for (int px = 2; px < W; px += 6)
                {
                    double ispec = 0.0, idiff = 0.0;
                    for (int i = 0; i < S; i++)
                        for (int j = 0; j < S; j++)
                        {
                            Vector3 o, d;
                            rig.Ray(px + (i + 0.5f) / S, py + (j + 0.5f) / S, out o, out d);
                            Vector3 p = o + d * (-o.y / d.y);
                            double a, b;
                            LightIntegral(t, p, -d, lightC, lightR, N, out a, out b);
                            ispec += a; idiff += b;
                        }
                    ispec /= S * S; idiff /= S * S;
                    Vector4 gpu = Px(img, W, H, px, py);
                    pixels++;
                    for (int c = 0; c < 3; c++)
                    {
                        double ex = le * (ispec + bf[c] * idiff);
                        double e = (gpu[c] - ex) / ex;
                        errs.Add(e);
                        maxRel = Math.Max(maxRel, Math.Abs(e));
                    }
                }
            double mean = 0.0, m2 = 0.0;
            foreach (double e in errs) { mean += e; m2 += e * e; }
            mean /= errs.Count;
            double rms = Math.Sqrt(m2 / errs.Count), se = rms / Math.Sqrt(pixels);
            Check("C3 direct light (light sampling + material sampling + MIS), " + name, Math.Abs(mean) < Math.Max(0.005, 4.0 * se),
                  string.Format("{0} pixels at 4096 samples: mean difference {1:+0.000;-0.000} %, per-pixel noise {2:F2} % (largest {3:F2} %)",
                                pixels, mean * 100.0, rms * 100.0, maxRel * 100.0));
        }
    }

    // ------------------------------------------------------------------ F. conductors (metals)
    private static readonly string[] Metals = { "Conductor_Gold", "Conductor_Copper", "Conductor_Silver", "Conductor_Aluminum", "Conductor_RawSteel" };

    private static void SectionF(MD ground)
    {
        var metals = new Dictionary<string, MC>();
        foreach (string p in Metals)
        {
            metals[p] = Find<MC>(p);
            if (metals[p] == null) throw new Exception(p + ".asset not found");
        }

        // F1 the closed-form conductor Fresnel vs an independent complex-number computation (Snell's law with n + ik)
        double worst = 0.0;
        foreach (var kv in metals)
        {
            CT t = kv.Value.Tables;
            for (int c = 0; c < 3; c++)
                for (int i = 0; i <= 1000; i++)
                {
                    double ci = i / 1000.0;
                    worst = Math.Max(worst, Math.Abs(MM.FresnelConductor(ci, t.N[c], t.K[c]) - FresnelComplex(ci, t.N[c], t.K[c])));
                }
        }
        Check("F1 conductor Fresnel equations vs complex Snell's law (independent computation)", worst < 1e-10, string.Format("largest difference {0:E1} (5 metals x 3 colors x 1001 angles)", worst));

        // F2 limits: F(0 deg) = F0 = ((n-1)^2 + k^2) / ((n+1)^2 + k^2), F(90 deg) = 1
        worst = 0.0;
        var sb = new StringBuilder();
        foreach (var kv in metals)
        {
            CT t = kv.Value.Tables;
            for (int c = 0; c < 3; c++)
            {
                worst = Math.Max(worst, Math.Abs(MM.FresnelConductor(1.0, t.N[c], t.K[c]) - t.F0[c]));
                worst = Math.Max(worst, Math.Abs(MM.FresnelConductor(0.0, t.N[c], t.K[c]) - 1.0));
            }
            sb.AppendFormat("{0} ({1:F3}, {2:F3}, {3:F3}); ", kv.Key.Replace("Conductor_", ""), t.F0[0], t.F0[1], t.F0[2]);
        }
        Check("F2 Fresnel limits: F0 at normal incidence, 100 % at grazing", worst < 1e-12, string.Format("largest error {0:E1}", worst));
        Info("F2 metal color = F0 (red, green, blue)", sb.ToString());

        // F3 energy: with F = 1 a rough metal loses no light (brute-force integration of the BRDF, no sampling involved)
        double lo = 9.0, hi = -9.0;
        var f = new double[3];
        foreach (double rough in new[] { 0.3, 0.6, 1.0 })
        {
            var t = new CT();
            t.Compute(rough, new[] { 0.2, 0.4, 1.4 }, new[] { 3.4, 2.3, 1.8 }, true);
            foreach (double mo in new[] { 1.0, 0.5, 0.2 })
            {
                double vx = Math.Sqrt(1.0 - mo * mo), sum = 0.0;
                const int nt = 3000, np = 600;
                for (int i = 0; i < nt; i++)
                {
                    double th = (i + 0.5) / nt * Math.PI / 2.0, st = Math.Sin(th), ct = Math.Cos(th);
                    for (int j = 0; j < np; j++)
                    {
                        double ph = (j + 0.5) / np * 2.0 * Math.PI;
                        t.Eval(vx, 0.0, mo, st * Math.Cos(ph), st * Math.Sin(ph), ct, true, f);
                        sum += f[0] * ct * st;
                    }
                }
                sum *= (Math.PI / 2.0 / nt) * (2.0 * Math.PI / np);
                lo = Math.Min(lo, sum); hi = Math.Max(hi, sum);
            }
        }
        Check("F3 white furnace of a rough metal (F = 1, brute-force integration)", lo > 0.997 && hi < 1.003,
              string.Format("{0:F2} % to {1:F2} % (roughness 0.3-1, view 0-78 deg)", lo * 100.0, hi * 100.0));

        // F4 reflectance never above 100 % with the real Fresnel
        double maxR = 0.0;
        foreach (var kv in metals)
            for (int c = 0; c < 3; c++)
                for (int i = 0; i <= 100; i++) maxR = Math.Max(maxR, kv.Value.Tables.ReflectanceAt(c, i / 100.0));
        Check("F4 metal reflectance stays at or below 100 % at every angle", maxR <= 1.0005, string.Format("largest {0:F3} %", maxR * 100.0));

        // F5 reciprocity
        var rng = new System.Random(777);
        double worstRel = 0.0;
        var f1 = new double[3];
        var f2 = new double[3];
        foreach (var kv in metals)
        {
            CT t = kv.Value.Tables;
            for (int i = 0; i < 4000; i++)
            {
                double vx, vy, vz, lx, ly, lz;
                RandomDir(rng, out vx, out vy, out vz);
                RandomDir(rng, out lx, out ly, out lz);
                t.Eval(vx, vy, vz, lx, ly, lz, false, f1);
                t.Eval(lx, ly, lz, vx, vy, vz, false, f2);
                for (int c = 0; c < 3; c++) worstRel = Math.Max(worstRel, Math.Abs(f1[c] - f2[c]) / Math.Max(Math.Max(f1[c], f2[c]), 1e-30));
            }
        }
        Check("F5 reciprocity of the metal BRDF", worstRel < 1e-9, string.Format("largest relative difference {0:E1}", worstRel));

        // F6 GPU Fresnel view of a gold sphere, per color
        MC gold = metals["Conductor_Gold"];
        CT tg = gold.Tables;
        using (var rig = SphereRig(gold, ground, so => { Mode(so, 3); Samples(so, 16, 1); }))
        {
            rig.Frames(64);
            Stats s = Compare(rig, rig.Read(), 8, (mu, n) => new Vector3((float)MM.FresnelConductor(mu, tg.N[0], tg.K[0]),
                                                                          (float)MM.FresnelConductor(mu, tg.N[1], tg.K[1]),
                                                                          (float)MM.FresnelConductor(mu, tg.N[2], tg.K[2])), 3, 0.4);
            Check("F6 GPU gold Fresnel per color vs C#", s.N > 1000 && s.MaxAbs < 3e-3, string.Format("{0} pixels, largest error {1:F6}, mean {2:F7}", s.N, s.MaxAbs, s.MeanAbs));
        }

        // F7 GPU white furnace of metal spheres (F = 1): roughness alone must lose no light
        foreach (string name in new[] { "Conductor_Gold", "Conductor_RawSteel" })
        {
            using (var rig = SphereRig(metals[name], ground, so => { Furnace(so, true); Samples(so, 32, 1); }))
            {
                rig.Frames(32);
                Stats s = Compare(rig, rig.Read(), 6, (mu, n) => Vec(1.0), 1, 0.0);
                Check("F7 GPU white furnace, " + name.Replace("Conductor_", ""), s.N > 1000 && Math.Abs(s.Bias) < Math.Max(1e-3, 4.0 * s.SE),
                      string.Format("{0} pixels at 1024 samples: GPU mean {1:F5}, expected 1, difference {2:+0.00000;-0.00000} (noise {3:F5})", s.N, s.MeanGpu, s.Bias, s.SE));
            }
        }

        // F8 GPU colored furnace: tinted reflectance per color vs the C# tables
        foreach (string name in new[] { "Conductor_Gold", "Conductor_Copper", "Conductor_Aluminum" })
        {
            CT t = metals[name].Tables;
            using (var rig = SphereRig(metals[name], ground, so => { Furnace(so, false); Samples(so, 32, 1); }))
            {
                rig.Frames(32);
                Vector4[] img = rig.Read();
                Stats s = Compare(rig, img, 6, (mu, n) => new Vector3((float)t.ReflectanceAt(0, mu), (float)t.ReflectanceAt(1, mu), (float)t.ReflectanceAt(2, mu)), 3, 0.0);
                Check("F8 GPU metal reflectance per color, " + name.Replace("Conductor_", ""), s.N > 1000 && Math.Abs(s.Bias) < Math.Max(1e-3, 4.0 * s.SE),
                      string.Format("{0} pixels x 3 colors: GPU mean {1:F5}, model {2:F5}, difference {3:+0.00000;-0.00000} (noise {4:F5})", s.N, s.MeanGpu, s.MeanExp, s.Bias, s.SE));
                Vector3 c = CenterMean(rig, img, 2);
                Info("   straight-on pixels, " + name.Replace("Conductor_", ""), string.Format("GPU ({0:F4}, {1:F4}, {2:F4}) vs metal reflectance ({3:F4}, {4:F4}, {5:F4})",
                     c.x, c.y, c.z, t.ReflectanceAt(0, 1.0), t.ReflectanceAt(1, 1.0), t.ReflectanceAt(2, 1.0)));
            }
        }

        // F9 GPU direct light on a metal ground (tinted highlight; light sampling + material sampling + MIS)
        foreach (string name in new[] { "Conductor_Copper", "Conductor_Aluminum" })
            DirectLightConductor(metals[name], name.Replace("Conductor_", ""));
    }

    private static double FresnelComplex(double ci, double n, double k)
    {
        var eta = new System.Numerics.Complex(n, k);
        var ct = System.Numerics.Complex.Sqrt(1.0 - (1.0 - ci * ci) / (eta * eta));
        var rs = (ci - eta * ct) / (ci + eta * ct);
        var rp = (eta * ci - ct) / (eta * ci + ct);
        return 0.5 * (rs.Magnitude * rs.Magnitude + rp.Magnitude * rp.Magnitude);
    }

    // Same scene as DirectLight, with a metal ground. Reference: C# metal BRDF integrated over the light's cone.
    private static void DirectLightConductor(MC m, string name)
    {
        const int W = 64, H = 64, S = 4, N = 96;
        var camPos = new Vector3(0.0f, 2.5f, -2.5f);
        Quaternion rot = Quaternion.LookRotation(new Vector3(0.0f, -2.5f, 2.5f));
        var lightC = new Vector3(0.0f, 2.5f, 2.5f);
        const float lightR = 0.3f, le = 100.0f;
        CT t = m.Tables;
        using (var rig = new Rig(W, H, camPos, rot, 40.0f))
        {
            rig.Set(so =>
            {
                Base(so, null);
                so.FindProperty("groundMaterial").objectReferenceValue = m;
                NoSpheres(so);
                so.FindProperty("groundEnabled").boolValue = true;
                so.FindProperty("groundHeightMM").floatValue = 0.0f;
                so.FindProperty("lightEnabled").boolValue = true;
                so.FindProperty("lightPositionMM").vector3Value = lightC / MmToUnit;
                so.FindProperty("lightRadiusMM").floatValue = lightR / MmToUnit;
                so.FindProperty("lightColor").colorValue = Color.white;
                so.FindProperty("lightRadiance").floatValue = le;
                so.FindProperty("skyIntensity").floatValue = 0.0f;
                Samples(so, 32, 1);
            });
            rig.Frames(128);
            Vector4[] img = rig.Read();
            var errs = new List<double>();
            double maxRel = 0.0;
            int pixels = 0;
            var acc = new double[3];
            for (int py = 2; py < H; py += 6)
                for (int px = 2; px < W; px += 6)
                {
                    var sum = new double[3];
                    for (int i = 0; i < S; i++)
                        for (int j = 0; j < S; j++)
                        {
                            Vector3 o, d;
                            rig.Ray(px + (i + 0.5f) / S, py + (j + 0.5f) / S, out o, out d);
                            Vector3 p = o + d * (-o.y / d.y);
                            LightIntegralConductor(t, p, -d, lightC, lightR, N, acc);
                            for (int c = 0; c < 3; c++) sum[c] += acc[c];
                        }
                    Vector4 gpu = Px(img, W, H, px, py);
                    double ref0 = le * (sum[0] + sum[1] + sum[2]) / (3 * S * S);
                    pixels++;
                    for (int c = 0; c < 3; c++)
                    {
                        double ex = le * sum[c] / (S * S);
                        if (ex < 1e-3 * ref0 || ex < 1e-6) continue;   // skip pixels with almost no reflected light (no highlight there)
                        double e = (gpu[c] - ex) / ex;
                        errs.Add(e);
                        maxRel = Math.Max(maxRel, Math.Abs(e));
                    }
                }
            double mean = 0.0, m2 = 0.0;
            foreach (double e in errs) { mean += e; m2 += e * e; }
            mean /= Math.Max(errs.Count, 1);
            double rms = Math.Sqrt(m2 / Math.Max(errs.Count, 1)), se = rms / Math.Sqrt(Math.Max(errs.Count / 3.0, 1.0));
            Check("F9 GPU direct light on metal (tinted highlight, light + material sampling + MIS), " + name, errs.Count > 30 && Math.Abs(mean) < Math.Max(0.005, 4.0 * se),
                  string.Format("{0} values at 4096 samples: mean difference {1:+0.000;-0.000} %, per-pixel noise {2:F2} % (largest {3:F2} %)",
                                errs.Count, mean * 100.0, rms * 100.0, maxRel * 100.0));
        }
    }

    // Light from the sphere light reflected by a metal ground point p toward v, per color (radiance / Le)
    private static void LightIntegralConductor(CT t, Vector3 p, Vector3 v, Vector3 lc, float lr, int n, double[] result)
    {
        result[0] = 0.0; result[1] = 0.0; result[2] = 0.0;
        double dx = lc.x - p.x, dy = lc.y - p.y, dz = lc.z - p.z;
        double d2 = dx * dx + dy * dy + dz * dz, r2 = (double)lr * lr;
        if (d2 <= r2) return;
        double sin2 = r2 / d2, omc = sin2 / (1.0 + Math.Sqrt(1.0 - sin2));
        double dl = Math.Sqrt(d2), wx = dx / dl, wy = dy / dl, wz = dz / dl;
        double ax = Math.Abs(wx) < 0.9 ? 1.0 : 0.0, ay = 1.0 - ax;
        double t1x = ay * wz, t1y = -ax * wz, t1z = ax * wy - ay * wx;
        double tl = Math.Sqrt(t1x * t1x + t1y * t1y + t1z * t1z);
        t1x /= tl; t1y /= tl; t1z /= tl;
        double t2x = wy * t1z - wz * t1y, t2y = wz * t1x - wx * t1z, t2z = wx * t1y - wy * t1x;
        double vx = v.x, vy = v.z, vz = v.y;
        var f = new double[3];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double cosT = 1.0 - (i + 0.5) / n * omc;
                double sinT = Math.Sqrt(Math.Max(1.0 - cosT * cosT, 0.0));
                double ph = 2.0 * Math.PI * (j + 0.5) / n, c = sinT * Math.Cos(ph), s = sinT * Math.Sin(ph);
                double lx = t1x * c + t2x * s + wx * cosT, ly = t1z * c + t2z * s + wz * cosT, lz = t1y * c + t2y * s + wy * cosT;
                if (lz <= 0.0) continue;
                t.Eval(vx, vy, vz, lx, ly, lz, false, f);
                for (int k = 0; k < 3; k++) result[k] += f[k] * lz;
            }
        double scale = 2.0 * Math.PI * omc / (n * n);
        for (int k = 0; k < 3; k++) result[k] *= scale;
    }

    // ------------------------------------------------------------------ D. convergence and bounce limit
    private static void SectionD(Dictionary<string, MD> mats, MD groundLight, MD groundDark)
    {
        MD chalk = mats["Dielectric_Chalk"];
        DT t = chalk.Tables;
        double[] g = DiffuseTable(t);
        double bf = t.BodyFactor(1.0);
        var spp = new List<double>();
        var rms = new List<double>();
        using (var rig = SphereRig(chalk, groundLight, so => { Furnace(so, true); Samples(so, 16, 1); }))
        {
            int done = 0;
            foreach (int frames in new[] { 1, 4, 16, 64, 256 })
            {
                rig.Frames(frames - done);
                done = frames;
                Stats s = Compare(rig, rig.Read(), 6, (mu, n) => Vec(t.SpecularAlbedoAt(mu) + bf * Lookup(g, mu)), 1, 0.2);
                spp.Add(frames * 16);
                rms.Add(s.Rms);
            }
        }
        double slope = Slope(spp, rms);
        var sb = new StringBuilder();
        for (int i = 0; i < spp.Count; i++) sb.AppendFormat("{0} samples {1:F5}; ", spp[i], rms[i]);
        Check("D1 no bias: the per-pixel error keeps falling as 1 / sqrt(samples)", slope < -0.4 && slope > -0.6,
              string.Format("log-log slope {0:F3} (ideal -0.500). Error: {1}", slope, sb));

        var bounces = new[] { 1, 2, 3, 4, 6, 8, 12 };
        var means = new double[bounces.Length];
        for (int k = 0; k < bounces.Length; k++)
        {
            int b = bounces[k];
            using (var rig = new Rig(160, 90, new Vector3(0.0f, 1.0f, -1.41f), Quaternion.identity, 60.0f))
            {
                rig.Set(so =>
                {
                    Base(so, groundLight);
                    so.FindProperty("layout").enumValueIndex = 0;   // Row
                    SerializedProperty rows = so.FindProperty("rowMaterials");
                    rows.arraySize = Presets.Length;
                    for (int i = 0; i < Presets.Length; i++) rows.GetArrayElementAtIndex(i).objectReferenceValue = mats[Presets[i]];
                    so.FindProperty("groundCheckerMaterial").objectReferenceValue = groundDark;
                    so.FindProperty("groundCheckerMM").floatValue = 2.0f;
                    so.FindProperty("groundEnabled").boolValue = true;
                    so.FindProperty("lightEnabled").boolValue = true;
                    so.FindProperty("skyIntensity").floatValue = 0.5f;
                    Samples(so, 32, b);
                });
                rig.Frames(16);   // 512 samples per pixel
                double sum = 0.0;
                foreach (Vector4 p in rig.Read()) sum += 0.2126 * p.x + 0.7152 * p.y + 0.0722 * p.z;
                means[k] = sum / (rig.W * rig.H);
            }
        }
        var line = new StringBuilder();
        bool rising = true;
        for (int k = 0; k < bounces.Length; k++)
        {
            line.AppendFormat("{0} bounce{1}: {2:F2} %; ", bounces[k], bounces[k] == 1 ? "" : "s", means[k] / means[bounces.Length - 1] * 100.0);
            if (k > 0 && means[k] < means[k - 1] * 0.997) rising = false;
        }
        Check("D2 light kept by the bounce limit (default scene, % of 12 bounces)", rising, line + "default is 4");
    }

    // ------------------------------------------------------------------ G. transmissive (glass, water, ice)
    private static readonly string[] TransmissivePresets = { "Transmissive_Glass", "Transmissive_Water", "Transmissive_Ice",
                                                             "Transmissive_FrostedGlass", "Transmissive_CloudyIce", "Transmissive_CrackedIce",
                                                             "Transmissive_RippledWater", "Transmissive_Diamond", "Transmissive_Sapphire" };
    private const int GlassBounces = 48;   // enough events that cutting paths off inside the glass costs well under 0.01 %

    private static void SectionG(MD ground)
    {
        var mt = new Dictionary<string, MT>();
        foreach (string p in TransmissivePresets)
        {
            mt[p] = Find<MT>(p);
            if (mt[p] == null) throw new Exception(p + ".asset not found");
        }

        // G0 the presets are physically valid
        var sb = new StringBuilder();
        bool presetsOk = true;
        foreach (var kv in mt)
        {
            presetsOk &= kv.Value.Status == "OK";
            Vector3 a = kv.Value.Absorption;
            sb.AppendFormat("{0}: n {1:F3}, absorption per cm ({2:F4}, {3:F4}, {4:F4}); ", kv.Key.Replace("Transmissive_", ""), kv.Value.IndexN, a.x, a.y, a.z);
        }
        Check("G0 presets are physically valid (index in range, transmittance between 0 and 1)", presetsOk, sb.ToString());

        // G1 Snell's law and total internal reflection (C# math)
        var rng = new System.Random(4242);
        double worst = 0.0;
        int refracted = 0, reflected = 0, wrongTir = 0;
        for (int i = 0; i < 20000; i++)
        {
            double eta = (i % 2 == 0) ? 1.0 / 1.52 : 1.52;   // into glass, or out of it
            double mu = Math.Max(rng.NextDouble(), 1e-4), ph = 2.0 * Math.PI * rng.NextDouble(), s = Math.Sqrt(1.0 - mu * mu);
            double dx = s * Math.Cos(ph), dy = s * Math.Sin(ph), dz = -mu;   // toward a surface whose normal is +z
            double tx, ty, tz;
            bool ok = MM.Refract(dx, dy, dz, 0.0, 0.0, 1.0, eta, out tx, out ty, out tz);
            bool mustReflect = eta * eta * (1.0 - mu * mu) > 1.0;
            if (ok == mustReflect) wrongTir++;
            if (!ok) { reflected++; continue; }
            refracted++;
            // Snell: the part along the surface is scaled by n_in / n_out, and the result is a unit vector
            worst = Math.Max(worst, Math.Max(Math.Abs(tx - eta * dx), Math.Abs(ty - eta * dy)));
            worst = Math.Max(worst, Math.Abs(Math.Sqrt(tx * tx + ty * ty + tz * tz) - 1.0));
        }
        Check("G1 refraction follows Snell's law, total internal reflection exactly where it must", worst < 1e-9 && wrongTir == 0,
              string.Format("largest error {0:E1} over {1} refractions; {2} total internal reflections, {3} misplaced", worst, refracted, reflected, wrongTir));

        // G2 a clear slab loses no light, an absorbing slab never gains any
        double worstSum = 0.0;
        bool noGain = true;
        foreach (double R in new[] { 0.02, 0.04, 0.1, 0.3, 0.6, 0.9 })
            foreach (double A in new[] { 1.0, 0.9, 0.5, 0.1 })
            {
                double rs, ts;
                MM.Slab(R, A, out rs, out ts);
                if (A == 1.0) worstSum = Math.Max(worstSum, Math.Abs(rs + ts - 1.0));
                if (rs < 0.0 || ts < 0.0 || rs + ts > 1.0 + 1e-12) noGain = false;
            }
        Check("G2 slab: a clear slab reflects + transmits 100 %, an absorbing one never more", worstSum < 1e-12 && noGain,
              string.Format("largest error {0:E1}", worstSum));

        MT glass = mt["Transmissive_Glass"];

        // G3 white furnace: a perfectly clear glass sphere (nothing absorbed) in a sky of radiance 1 must look exactly 1:
        // reflection and refraction move light around but never lose or create any.
        // Both furnace checks also report the pixels facing the camera (cos 0.3 or more) on their own: any light lost only at
        // the rim (grazing hits, many internal reflections) shows up as a difference between the two lines.
        Func<Vector3, Vector3> uniformSky = d => Vector3.one;
        MT clear = MakeTransmissive(1.52f, Color.white);
        try
        {
            using (var rig = SphereRig(clear, ground, so => { Furnace(so, true); Samples(so, 32, GlassBounces); }))
            {
                rig.Frames(32);
                Vector4[] img = rig.Read();
                Stats all = Compare(rig, img, 4, (mu, n) => Vec(1.0), 1, 0.0);
                Check("G3 white furnace, perfectly clear glass sphere (reflection and refraction keep all the light)", all.N > 1000 && Math.Abs(all.Bias) < Math.Max(1e-3, 4.0 * all.SE),
                      string.Format("{0} pixels at 1024 samples: GPU mean {1:F5}, expected 1, difference {2:+0.00000;-0.00000} (noise {3:F5})", all.N, all.MeanGpu, all.Bias, all.SE));
                double cior = clear.IndexN;
                Vector3 csig = clear.Absorption;
                Stats cut = CompareSphere(rig, img, 4, (o, d, nrm, mu) => ExpectSphere(o, d, SphereCenter, SphereRadius, cior, csig, false, 0, GlassBounces, uniformSky), 1, 0.0);
                Info("   same, vs the exact value with the same " + GlassBounces + "-bounce limit", string.Format("expected {0:F5}, difference {1:+0.00000;-0.00000} (noise {2:F5})", cut.MeanExp, cut.Bias, cut.SE));
                Stats inner = Compare(rig, img, 4, (mu, n) => Vec(1.0), 1, 0.3);
                Info("   same, only pixels facing the camera", string.Format("{0} pixels: GPU mean {1:F5}, difference {2:+0.00000;-0.00000} (noise {3:F5})", inner.N, inner.MeanGpu, inner.Bias, inner.SE));
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(clear); }

        // G3b the glass preset absorbs about 1 % per cm, so in the same furnace it must look slightly darker, by exactly
        // what its absorption along every path predicts
        using (var rig = SphereRig(glass, ground, so => { Furnace(so, true); Samples(so, 32, GlassBounces); }))
        {
            rig.Frames(32);
            Vector4[] img = rig.Read();
            double gior = glass.IndexN;
            Vector3 gsig = glass.Absorption;
            Func<Vector3, Vector3, Vector3, double, Vector3> exact = (o, d, nrm, mu) => ExpectSphere(o, d, SphereCenter, SphereRadius, gior, gsig, false, 0, GlassBounces, uniformSky);
            Stats s = CompareSphere(rig, img, 4, exact, 1, 0.0);
            Check("G3b white furnace, glass preset (absorbs about 1 % per cm): GPU vs exact expected value", s.N > 1000 && Math.Abs(s.Bias) < Math.Max(1e-3, 4.0 * s.SE),
                  string.Format("{0} pixels at 1024 samples: GPU mean {1:F5}, expected {2:F5}, difference {3:+0.00000;-0.00000} (noise {4:F5})", s.N, s.MeanGpu, s.MeanExp, s.Bias, s.SE));
            Stats inner = CompareSphere(rig, img, 4, exact, 1, 0.3);
            Info("   same, only pixels facing the camera", string.Format("{0} pixels: GPU mean {1:F5}, expected {2:F5}, difference {3:+0.00000;-0.00000} (noise {4:F5})", inner.N, inner.MeanGpu, inner.MeanExp, inner.Bias, inner.SE));
        }

        // G4 refraction direction, Fresnel and absorption together: under a sky that changes with direction, every pixel
        // depends on where the light was bent. The C# reference follows the same events and averages each choice exactly.
        var zen = new Vector3(0.2f, 0.4f, 0.9f);
        var hor = new Vector3(1.0f, 1.0f, 1.0f);
        var below = new Vector3(0.1f, 0.1f, 0.1f);
        Func<Vector3, Vector3> sky = d => d.y < 0.0f ? below : Vector3.Lerp(hor, zen, Mathf.Sqrt(Mathf.Clamp01(d.y)));
        MT absorber = MakeTransmissive(1.5f, new Color(0.6f, 0.8f, 0.9f, 1.0f));
        try
        {
            var tests = new[]
            {
                new KeyValuePair<string, MT>("clear glass", glass),
                new KeyValuePair<string, MT>("water", mt["Transmissive_Water"]),
                new KeyValuePair<string, MT>("test absorber (n 1.5, 1 cm lets through 60 / 80 / 90 %)", absorber)
            };
            foreach (var test in tests)
            {
                MT m = test.Value;
                double ior = m.IndexN;
                Vector3 sig = m.Absorption;
                using (var rig = SphereRig(m, ground, so => { GradientSky(so, zen, hor, below); Samples(so, 32, GlassBounces); }))
                {
                    rig.Frames(32);
                    Stats s = CompareSphere(rig, rig.Read(), 4,
                                            (o, d, nrm, mu) => ExpectSphere(o, d, SphereCenter, SphereRadius, ior, sig, false, 0, GlassBounces, sky), 3, 0.0);
                    Check("G4 refraction and absorption vs exact expected value, " + test.Key, s.N > 1000 && Math.Abs(s.Bias) < Math.Max(0.005, 4.0 * s.SE),
                          string.Format("{0} pixels x 3 colors at 1024 samples: GPU mean {1:F5}, expected {2:F5}, difference {3:+0.00000;-0.00000} (noise {4:F5}), per-pixel spread {5:F4}",
                                        s.N, s.MeanGpu, s.MeanExp, s.Bias, s.SE, s.Rms));
                }
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(absorber); }

        // G5 Fresnel at the glass surface, GPU float vs C# double
        using (var rig = SphereRig(glass, ground, so => { Mode(so, 3); Samples(so, 16, 1); }))
        {
            rig.Frames(64);
            double n = glass.IndexN;
            Stats s = Compare(rig, rig.Read(), 8, (mu, nrm) => Vec(MM.FresnelExact(mu, n)), 1, 0.4);
            Check("G5 Fresnel reflectance of the glass surface, GPU vs C#", s.N > 1000 && s.MaxAbs < 3e-3,
                  string.Format("{0} pixels, largest error {1:F6}, mean {2:F7}", s.N, s.MaxAbs, s.MeanAbs));
        }

        // G6 frosted glass: single-scattering microfacets alone drop the light that would bounce between microfacets
        // (the INFO line shows how much). Each frosted crossing is divided by that albedo, so a clear frosted sphere must
        // keep all the light.
        foreach (float rough in new[] { 0.3f, 0.6f })
        {
            MT frosted = MakeTransmissive(1.52f, Color.white);
            SetMT(frosted, "surfaceRoughness", rough);
            try
            {
                using (var rig = SphereRig(frosted, ground, so => { Furnace(so, true); Samples(so, 32, 256); }))
                {
                    rig.Frames(32);
                    Stats s = Compare(rig, rig.Read(), 4, (mu, nrm) => Vec(1.0), 1, 0.0);
                    Check("G6 white furnace, frosted clear glass (roughness " + rough.ToString("F1") + ") keeps all the light",
                          s.N > 1000 && Math.Abs(s.Bias) < Math.Max(2e-3, 4.0 * s.SE),
                          string.Format("{0} pixels at 1024 samples, 256 bounces: GPU mean {1:F5}, expected 1, difference {2:+0.00000;-0.00000} (noise {3:F5})", s.N, s.MeanGpu, s.Bias, s.SE));
                    Info("   single-scattering albedo before compensation, entering / leaving",
                         string.Format("straight on {0:F2} % / {1:F2} %, at 60 deg {2:F2} % / {3:F2} %",
                                       MM.RoughInterfaceAlbedo(1.0, 1.0, 1.52, rough, 96) * 100.0, MM.RoughInterfaceAlbedo(1.0, 1.52, 1.0, rough, 96) * 100.0,
                                       MM.RoughInterfaceAlbedo(0.5, 1.0, 1.52, rough, 96) * 100.0, MM.RoughInterfaceAlbedo(0.5, 1.52, 1.0, rough, 96) * 100.0));
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(frosted); }
        }

        // G7 scattering inside: with nothing absorbed, scattering only moves light around. A different strength per color
        // tests the per-color weights of the distance sampling.
        MT cloudy = MakeTransmissive(1.31f, Color.white);
        SetMT(cloudy, "scatteringPerCm", new Vector3(1.0f, 2.0f, 4.0f));
        SetMT(cloudy, "anisotropyG", 0.5f);
        try
        {
            using (var rig = SphereRig(cloudy, ground, so => { Furnace(so, true); Samples(so, 32, 256); }))
            {
                rig.Frames(32);
                Stats s = Compare(rig, rig.Read(), 4, (mu, nrm) => Vec(1.0), 3, 0.0);
                Check("G7 white furnace, scattering inside (1 / 2 / 4 per cm, g 0.5, nothing absorbed) keeps all the light",
                      s.N > 1000 && Math.Abs(s.Bias) < Math.Max(2e-3, 4.0 * s.SE),
                      string.Format("{0} pixels x 3 colors at 1024 samples, 256 bounces: GPU mean {1:F5}, expected 1, difference {2:+0.00000;-0.00000} (noise {3:F5})", s.N, s.MeanGpu, s.Bias, s.SE));
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(cloudy); }

        // G8 Henyey-Greenstein sampling: the mean cosine of the scattered directions equals g
        var hrng = new System.Random(77);
        double worstG = 0.0;
        foreach (double gg in new[] { -0.5, 0.0, 0.3, 0.8 })
        {
            double sum = 0.0;
            const int N = 400000;
            for (int i = 0; i < N; i++) sum += MM.SampleHGCos(gg, hrng.NextDouble());
            worstG = Math.Max(worstG, Math.Abs(sum / N - gg));
        }
        Check("G8 scattering direction: mean cosine of sampled directions equals g (g = -0.5, 0, 0.3, 0.8)", worstG < 3e-3,
              string.Format("largest difference {0:F5} over 400000 samples each", worstG));

        // G9 crack reflectance: between 0 and 1, the slab formula at normal incidence, everything reflected beyond the critical angle
        bool sheetOk = true;
        double sheetWorst = 0.0;
        foreach (double nb in new[] { 1.31, 1.52 })
        {
            double crit = Math.Sqrt(1.0 - 1.0 / (nb * nb));   // cosine of the critical angle
            for (int i = 0; i <= 1000; i++)
            {
                double mu = i / 1000.0;
                double Rs = MM.SheetReflectance(mu, nb);
                if (Rs < 0.0 || Rs > 1.0 + 1e-12) sheetOk = false;
                if (mu < crit - 1e-9 && Math.Abs(Rs - 1.0) > 1e-12) sheetOk = false;
            }
            double R0 = MM.F0FromIor(nb), rs, ts;
            MM.Slab(R0, 1.0, out rs, out ts);
            sheetWorst = Math.Max(sheetWorst, Math.Abs(MM.SheetReflectance(1.0, nb) - rs));
        }
        Check("G9 crack (thin air sheet): reflectance in 0..1, equals the clear-slab formula, 100 % beyond the critical angle",
              sheetOk && sheetWorst < 1e-12, string.Format("largest difference to the slab formula {0:E1}", sheetWorst));

        // G10 inclusions: clear ice with air bubbles and cracks in a white furnace. Nothing is absorbed, but a crack or a
        // bubble can turn light into an orbit along the inside of the sphere (total internal reflection at the same angle
        // every time) that never meets anything again: such paths end at the bounce limit, at any limit. So the GPU is
        // compared with an independent double-precision twin of the same scene, same layout and same bounce limit, and
        // the INFO line shows how much light that twin finds trapped.
        foreach (int variant in new[] { 0, 1, 2 })   // 0 bubbles and cracks (the check), 1 bubbles only, 2 cracks only (INFO)
        {
            MT cracked = MakeTransmissive(1.31f, Color.white);
            SetMT(cracked, "bubbleCount", variant == 2 ? 0 : 20);
            SetMT(cracked, "bubbleSize", 0.08f);
            SetMT(cracked, "crackCount", variant == 1 ? 0 : 6);
            SetMT(cracked, "crackSize", 0.35f);
            try
            {
                using (var rig = SphereRig(cracked, ground, so => { Furnace(so, true); Samples(so, 32, 256); }))
                {
                    rig.Frames(32);
                    Vector4[] img = rig.Read();
                    List<ML.Inclusion> layout = ML.Inclusions(cracked, SphereCenter, SphereRadius);
                    var prng = new System.Random(2024);
                    long paths = 0, cut = 0;
                    Stats s = CompareSphere(rig, img, 4, (o, d, nrm, mu) =>
                    {
                        double sum = 0.0;
                        for (int k = 0; k < 4; k++)
                        {
                            bool wasCut;
                            sum += InclusionPath(o, d, layout, 1.31, 256, prng, out wasCut);
                            paths++; if (wasCut) cut++;
                        }
                        return Vec(sum / 4.0);
                    }, 1, 0.0);
                    string what = layout.FindAll(i => !i.crack).Count + " air bubbles and " + layout.FindAll(i => i.crack).Count + " cracks";
                    string detail = string.Format("{0} pixels at 1024 samples, 256 bounces: GPU mean {1:F5}, twin {2:F5}, difference {3:+0.00000;-0.00000} (noise {4:F5}); twin paths cut at the limit {5:F3} %",
                                                  s.N, s.MeanGpu, s.MeanExp, s.Bias, s.SE, 100.0 * cut / Math.Max(paths, 1));
                    if (variant == 0)
                        Check("G10 white furnace, clear ice with " + what + ": GPU vs double-precision twin, same layout and bounce limit",
                              s.N > 1000 && Math.Abs(s.Bias) < Math.Max(1e-3, 4.0 * s.SE), detail);
                    else
                        Info("   same, " + what, detail);
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(cracked); }
        }

        // G11 rippled surface, white furnace: a tilted normal never loses light. A reflection or refraction that the tilt
        // sends to the wrong side of the real surface is mirrored back across it, keeping its event and its light.
        MT rippled = MakeTransmissive(1.333f, Color.white);
        SetMT(rippled, "waveHeightMM", 0.4f);
        SetMT(rippled, "waveLengthMM", 5.0f);
        try
        {
            using (var rig = SphereRig(rippled, ground, so => { Furnace(so, true); Samples(so, 32, 256); }))
            {
                rig.Frames(32);
                Stats s = Compare(rig, rig.Read(), 4, (mu, nrm) => Vec(1.0), 1, 0.0);
                Check("G11 white furnace, clear rippled water (RMS tilt " + rippled.RippleSlopeDeg.ToString("F1") + " deg) keeps all the light",
                      s.N > 1000 && Math.Abs(s.Bias) < Math.Max(1e-3, 4.0 * s.SE),
                      string.Format("{0} pixels at 1024 samples, 256 bounces: GPU mean {1:F5}, expected 1, difference {2:+0.00000;-0.00000} (noise {3:F5})", s.N, s.MeanGpu, s.Bias, s.SE));
            }
            // the RMS tilt shown in the Inspector, against the tilt measured on 20000 random points of a sphere
            var wrng = new System.Random(11);
            double sumT2 = 0.0;
            const int WN = 20000;
            for (int i = 0; i < WN; i++)
            {
                double x, y, z;
                RandomDir(wrng, out x, out y, out z);
                if (wrng.NextDouble() < 0.5) z = -z;   // the whole sphere
                double ox, oy, oz;
                MM.WaveNormal(x, y, z, x, y, z, 1.0, rippled.WaveAmplitude, rippled.WaveNumber, rippled.WaveSeed, out ox, out oy, out oz);
                double c = Math.Max(-1.0, Math.Min(1.0, ox * x + oy * y + oz * z));
                double tn = Math.Tan(Math.Acos(c));
                sumT2 += tn * tn;
            }
            Info("   RMS tilt shown in the Inspector vs measured on the surface",
                 string.Format("{0:F2} deg shown, {1:F2} deg measured on {2} points", rippled.RippleSlopeDeg, Math.Atan(Math.Sqrt(sumT2 / WN)) * 180.0 / Math.PI, WN));
        }
        finally { UnityEngine.Object.DestroyImmediate(rippled); }

        // G12 rippled surface vs the C# twin: under a sky that changes with direction every pixel depends on where its light
        // was bent, so the GPU must build the same ripples as the C# side (same hash, same tilt, same mirror rule). Besides
        // the mean, every pixel must be closer to the twin than to a flat surface: a different ripple pattern fails this.
        MT ripW = mt["Transmissive_RippledWater"];
        {
            double ior = ripW.IndexN;
            Vector3 sig = ripW.Absorption;
            var wave = new Wave { Amp = ripW.WaveAmplitude, K = ripW.WaveNumber, Seed = ripW.WaveSeed };
            using (var rig = SphereRig(ripW, ground, so => { GradientSky(so, zen, hor, below); Samples(so, 32, GlassBounces); }))
            {
                rig.Frames(32);
                Vector4[] img = rig.Read();
                Stats s = CompareSphere(rig, img, 4, (o, d, nrm, mu) => ExpectSphere(o, d, SphereCenter, SphereRadius, ior, sig, false, 0, GlassBounces, sky, wave), 3, 0.0);
                Stats flat = CompareSphere(rig, img, 4, (o, d, nrm, mu) => ExpectSphere(o, d, SphereCenter, SphereRadius, ior, sig, false, 0, GlassBounces, sky), 3, 0.0);
                Check("G12 rippled water preset (RMS tilt " + ripW.RippleSlopeDeg.ToString("F1") + " deg) vs C# twin, sky that changes with direction: the mean, and every pixel closer to the twin than to a flat surface",
                      s.N > 1000 && Math.Abs(s.Bias) < Math.Max(0.005, 4.0 * s.SE) && s.Rms < 0.7 * flat.Rms,
                      string.Format("{0} pixels x 3 colors at 1024 samples: GPU mean {1:F5}, twin {2:F5}, difference {3:+0.00000;-0.00000} (noise {4:F5}); per-pixel spread to the twin {5:F4}, to a flat surface {6:F4}",
                                    s.N, s.MeanGpu, s.MeanExp, s.Bias, s.SE, s.Rms, flat.Rms));
            }
        }

        // G13 index per color: the Cauchy curve from the index and the Abbe number gives exactly nF - nC = (nd - 1) / V, and
        // follows the measured (Sellmeier) curves of crown glass N-BK7 (SCHOTT) and diamond (Peter 1923) at the 3 channel
        // wavelengths (611, 549, 464 nm)
        double worstFit = 0.0, worstAbbe = 0.0;
        var sb13 = new StringBuilder();
        var glasses = new[]
        {
            new KeyValuePair<string, double[][]>("N-BK7", new[] { new[] { 1.03961212, 0.231792344, 1.01046945 }, new[] { 0.00600069867, 0.0200179144, 103.560653 } }),
            new KeyValuePair<string, double[][]>("diamond", new[] { new[] { 0.3306, 4.3356 }, new[] { 0.1750 * 0.1750, 0.1060 * 0.1060 } })
        };
        foreach (var gl in glasses)
        {
            double[] B = gl.Value[0], C = gl.Value[1];
            double nd = Sellmeier(MM.LambdaD, B, C);
            double V = (nd - 1.0) / (Sellmeier(MM.LambdaF, B, C) - Sellmeier(MM.LambdaC, B, C));
            worstAbbe = Math.Max(worstAbbe, Math.Abs(MM.CauchyIndex(nd, V, MM.LambdaF) - MM.CauchyIndex(nd, V, MM.LambdaC) - (nd - 1.0) / V));
            sb13.AppendFormat("{0}: nd {1:F4}, Abbe {2:F1}, index R / G / B", gl.Key, nd, V);
            for (int c = 0; c < 3; c++)
            {
                double l = MM.ChannelLambda[c], fit = MM.CauchyIndex(nd, V, l), meas = Sellmeier(l, B, C);
                worstFit = Math.Max(worstFit, Math.Abs(fit - meas));
                sb13.AppendFormat("{0}{1:F4}", c == 0 ? " " : " / ", fit);
            }
            sb13.Append("; ");
        }
        Check("G13 index per color (Cauchy curve from n and the Abbe number) vs the measured Sellmeier curves of N-BK7 glass and diamond",
              worstFit < 1e-3 && worstAbbe < 1e-12, sb13 + string.Format("largest difference {0:E1}", worstFit));

        // G14 dispersion, white furnace: from the first gem surface on, a path carries one color picked at random (times 3).
        // A clear sphere with a strong split (index 1.6, Abbe 8) must still look exactly 1 in every color.
        // G15 the same split with absorption, under a sky that changes with direction: each color must match the exact value
        // for its own index (C# twin, as in G4). Every pixel must also be closer to that than to the green index's value, so
        // a color that used another color's index fails.
        MT prism = MakeTransmissive(1.6f, Color.white);
        SetMT(prism, "abbeNumber", 8.0f);
        try
        {
            Vector3 ipc = prism.IndexPerColor;
            string split = string.Format("index {0:F3} / {1:F3} / {2:F3}", ipc.x, ipc.y, ipc.z);
            using (var rig = SphereRig(prism, ground, so => { Furnace(so, true); Samples(so, 32, GlassBounces); }))
            {
                rig.Frames(32);
                // each color on its own: the average of the 3 colors is 1 by construction (every path adds 3 to one color)
                Vector4[] img14 = rig.Read();
                bool ok14 = true;
                int n14 = 0;
                var sb14 = new StringBuilder();
                string[] cn = { "red", "green", "blue" };
                for (int c = 0; c < 3; c++)
                {
                    Stats s = CompareSphere(rig, img14, 4, (o, d, nrm, mu) => Vec(1.0), 1, 0.0, c);
                    ok14 &= s.N > 1000 && Math.Abs(s.Bias) < Math.Max(1e-3, 4.0 * s.SE);
                    n14 = s.N;
                    sb14.AppendFormat("{0} {1:F5} (noise {2:F5}){3}", cn[c], s.MeanGpu, s.SE, c < 2 ? ", " : "");
                }
                Check("G14 white furnace, clear sphere with dispersion (" + split + "), one color per path: keeps all the light in every color",
                      ok14, n14 + " pixels at 1024 samples, expected 1 in each color: " + sb14);
            }

            SetMT(prism, "slabTransmittance", new Color(0.6f, 0.8f, 0.9f, 1.0f));
            ipc = prism.IndexPerColor;
            Vector3 psig = prism.Absorption;
            using (var rig = SphereRig(prism, ground, so => { GradientSky(so, zen, hor, below); Samples(so, 32, GlassBounces); }))
            {
                rig.Frames(32);
                Vector4[] img = rig.Read();
                bool ok = true;
                var sb15 = new StringBuilder();
                string[] names = { "red", "green", "blue" };
                for (int c = 0; c < 3; c++)
                {
                    double nc = ipc[c];
                    Stats s = CompareSphere(rig, img, 4, (o, d, nrm, mu) => ExpectSphere(o, d, SphereCenter, SphereRadius, nc, psig, false, 0, GlassBounces, sky), 1, 0.0, c);
                    ok &= s.N > 1000 && Math.Abs(s.Bias) < Math.Max(0.005, 4.0 * s.SE);
                    sb15.AppendFormat("{0}: GPU {1:F5}, exact {2:F5}, difference {3:+0.00000;-0.00000} (noise {4:F5}), per-pixel spread {5:F4}", names[c], s.MeanGpu, s.MeanExp, s.Bias, s.SE, s.Rms);
                    if (c != 1)
                    {
                        double ng = ipc[1];
                        Stats wrong = CompareSphere(rig, img, 4, (o, d, nrm, mu) => ExpectSphere(o, d, SphereCenter, SphereRadius, ng, psig, false, 0, GlassBounces, sky), 1, 0.0, c);
                        ok &= s.Rms < wrong.Rms;
                        sb15.AppendFormat(" (to the green index {0:F4})", wrong.Rms);
                    }
                    sb15.Append(c < 2 ? "; " : "");
                }
                Check("G15 dispersion with absorption (" + split + ") vs exact value per color, sky that changes with direction", ok, sb15.ToString());
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(prism); }
    }

    private sealed class Wave { public double Amp, K; public uint Seed; }

    private static double Sellmeier(double lambdaUm, double[] B, double[] C)
    {
        double l2 = lambdaUm * lambdaUm, s = 1.0;
        for (int i = 0; i < B.Length; i++) s += B[i] * l2 / (l2 - C[i]);
        return Math.Sqrt(s);
    }

    // One path of the C# twin for G10: a smooth clear sphere (index ior) with air bubbles and cracks, under a sky of 1.
    // Same events as the GPU path loop: Fresnel choice at every surface, radiance factor (n1 / n2)^2 on refraction,
    // crack reflectance 2R / (1 + R), the same bounce counting. Double precision, no Russian roulette.
    private static double InclusionPath(Vector3 o3, Vector3 d3, List<ML.Inclusion> inc, double ior, int maxB, System.Random rng, out bool wasCut)
    {
        wasCut = false;
        const double eps = 1e-7;
        double ox = o3.x, oy = o3.y, oz = o3.z, dx = d3.x, dy = d3.y, dz = d3.z;
        { double l0 = Math.Sqrt(dx * dx + dy * dy + dz * dz); dx /= l0; dy /= l0; dz /= l0; }   // the camera ray is float: make it exactly unit length
        double beta = 1.0;
        for (int b = 0; b <= maxB; b++)
        {
            double best = 1e30, nx = 0, ny = 0, nz = 0;
            int what = -1;   // 0 outer surface, 1 bubble, 2 crack
            double t;
            if (TwinSphere(ox, oy, oz, dx, dy, dz, SphereCenter.x, SphereCenter.y, SphereCenter.z, SphereRadius, best, out t))
            { best = t; what = 0; nx = (ox + t * dx - SphereCenter.x) / SphereRadius; ny = (oy + t * dy - SphereCenter.y) / SphereRadius; nz = (oz + t * dz - SphereCenter.z) / SphereRadius; }
            foreach (var q in inc)
            {
                if (!q.crack)
                {
                    if (TwinSphere(ox, oy, oz, dx, dy, dz, q.center.x, q.center.y, q.center.z, q.radius, best, out t))
                    { best = t; what = 1; nx = (ox + t * dx - q.center.x) / q.radius; ny = (oy + t * dy - q.center.y) / q.radius; nz = (oz + t * dz - q.center.z) / q.radius; }
                }
                else
                {
                    double st = Math.Sin(q.theta), cx = st * Math.Cos(q.phi), cy = Math.Cos(q.theta), cz = st * Math.Sin(q.phi);
                    double dn = dx * cx + dy * cy + dz * cz;
                    if (Math.Abs(dn) < 1e-12) continue;
                    t = ((q.center.x - ox) * cx + (q.center.y - oy) * cy + (q.center.z - oz) * cz) / dn;
                    if (t <= eps || t >= best) continue;
                    double px = ox + t * dx - q.center.x, py = oy + t * dy - q.center.y, pz = oz + t * dz - q.center.z;
                    if (px * px + py * py + pz * pz > (double)q.radius * q.radius) continue;
                    best = t; what = 2; nx = cx; ny = cy; nz = cz;
                }
            }
            if (what < 0) return beta;   // sky
            if (b == maxB) { wasCut = true; return 0.0; }
            double hx = ox + best * dx, hy = oy + best * dy, hz = oz + best * dz;
            bool front = nx * dx + ny * dy + nz * dz < 0.0;
            if (!front) { nx = -nx; ny = -ny; nz = -nz; }
            double cosI = -(nx * dx + ny * dy + nz * dz);
            if (what == 2)
            {
                if (rng.NextDouble() < MM.SheetReflectance(cosI, ior))
                {
                    dx += 2.0 * cosI * nx; dy += 2.0 * cosI * ny; dz += 2.0 * cosI * nz;
                    ox = hx + nx * eps; oy = hy + ny * eps; oz = hz + nz * eps;
                }
                else { ox = hx + dx * eps; oy = hy + dy * eps; oz = hz + dz * eps; }
                continue;
            }
            double n1, n2;
            if (what == 1) { n1 = front ? ior : 1.0; n2 = front ? 1.0 : ior; }
            else { n1 = front ? 1.0 : ior; n2 = front ? ior : 1.0; }
            double F = MM.FresnelExact(cosI, n2 / n1);
            double tx, ty, tz;
            if (rng.NextDouble() >= F && MM.Refract(dx, dy, dz, nx, ny, nz, n1 / n2, out tx, out ty, out tz))
            {
                double l = Math.Sqrt(tx * tx + ty * ty + tz * tz);
                dx = tx / l; dy = ty / l; dz = tz / l;
                beta *= (n1 / n2) * (n1 / n2);
                ox = hx - nx * eps; oy = hy - ny * eps; oz = hz - nz * eps;
            }
            else
            {
                dx += 2.0 * cosI * nx; dy += 2.0 * cosI * ny; dz += 2.0 * cosI * nz;
                ox = hx + nx * eps; oy = hy + ny * eps; oz = hz + nz * eps;
            }
        }
        return 0.0;
    }

    private static bool TwinSphere(double ox, double oy, double oz, double dx, double dy, double dz, double cx, double cy, double cz, double r, double tMax, out double t)
    {
        t = 0.0;
        double px = ox - cx, py = oy - cy, pz = oz - cz;
        double b = px * dx + py * dy + pz * dz, cc = px * px + py * py + pz * pz - r * r, disc = b * b - cc;
        if (disc < 0.0) return false;
        double sq = Math.Sqrt(disc);
        t = -b - sq;
        if (t <= 1e-7) t = -b + sq;
        return t > 1e-7 && t < tMax;
    }

    private static void SetMT(MT m, string field, object value)
    {
        typeof(MT).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m, value);
        typeof(MB).GetMethod("MarkChanged", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m, null);
    }

    // A transmissive material made in code for a test (not saved). Its fields are private, so they are set by reflection,
    // then the material is marked changed so its results are recalculated.
    private static MT MakeTransmissive(float n, Color slab)
    {
        var m = ScriptableObject.CreateInstance<MT>();
        m.name = "Test transmissive";
        m.hideFlags = HideFlags.HideAndDontSave;
        typeof(MT).GetField("indexN", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m, n);
        typeof(MT).GetField("slabTransmittance", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m, slab);
        typeof(MB).GetMethod("MarkChanged", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m, null);
        return m;
    }

    private static void GradientSky(SerializedObject so, Vector3 zen, Vector3 hor, Vector3 below)
    {
        so.FindProperty("skyZenith").colorValue = new Color(zen.x, zen.y, zen.z, 1.0f);
        so.FindProperty("skyHorizon").colorValue = new Color(hor.x, hor.y, hor.z, 1.0f);
        so.FindProperty("skyBelow").colorValue = new Color(below.x, below.y, below.z, 1.0f);
        so.FindProperty("skyIntensity").floatValue = 1.0f;
    }

    // Expected radiance of a camera ray through a smooth transmissive sphere under a known sky. It repeats the path the GPU
    // runs (same events, same Fresnel, same radiance factors, same bounce limit) but takes the average over each
    // reflect / refract choice instead of drawing it, so it has no noise. b = events so far, maxB = the bounce limit.
    // wave = ripples on the surface (null = smooth): the same tilted normal and mirror rule as the GPU path loop.
    private static Vector3 ExpectSphere(Vector3 o, Vector3 d, Vector3 c, float r, double ior, Vector3 sigma, bool inside,
                                        int b, int maxB, Func<Vector3, Vector3> sky, Wave wave = null)
    {
        Vector3 oc = o - c;
        float B = Vector3.Dot(oc, d), Cc = oc.sqrMagnitude - r * r, disc = B * B - Cc;
        if (disc < 0.0f) return sky(d);
        float sq = Mathf.Sqrt(disc);
        float t = -B - sq;
        if (t <= 1e-5f) t = -B + sq;
        if (t <= 1e-5f) return sky(d);
        Vector3 att = inside ? new Vector3(Mathf.Exp(-sigma.x * t), Mathf.Exp(-sigma.y * t), Mathf.Exp(-sigma.z * t)) : Vector3.one;
        if (b == maxB) return Vector3.zero;   // the GPU stops here too
        Vector3 p = o + t * d;
        Vector3 nOut = (p - c) / r;
        bool front = Vector3.Dot(nOut, d) < 0.0f;
        Vector3 nf = front ? nOut : -nOut;   // faces the side the ray arrives from
        Vector3 ns = nf;                     // the surface the light sees: tilted by the ripples
        if (wave != null)
        {
            double sx, sy, sz;
            MM.WaveNormal(nf.x, nf.y, nf.z, p.x - c.x, p.y - c.y, p.z - c.z, front ? 1.0 : -1.0, wave.Amp, wave.K, wave.Seed, out sx, out sy, out sz);
            ns = new Vector3((float)sx, (float)sy, (float)sz);
            if (Vector3.Dot(-d, ns) <= 0.0f) ns = nf;
        }
        double cosI = Vector3.Dot(-d, ns);
        double F = MM.FresnelExact(cosI, front ? ior : 1.0 / ior);
        Vector3 refl = MirrorTo(d - 2.0f * Vector3.Dot(d, ns) * ns, nf, true);
        Vector3 result = (float)F * ExpectSphere(p + nf * 1e-4f, refl, c, r, ior, sigma, inside, b + 1, maxB, sky, wave);
        if (F < 1.0)
        {
            double eta = front ? 1.0 / ior : ior;
            double k = 1.0 - eta * eta * (1.0 - cosI * cosI);
            if (k >= 0.0)
            {
                Vector3 td = MirrorTo(((float)eta * d + (float)(eta * cosI - Math.Sqrt(k)) * ns).normalized, nf, false);
                double factor = front ? 1.0 / (ior * ior) : ior * ior;
                result += (float)((1.0 - F) * factor) * ExpectSphere(p - nf * 1e-4f, td, c, r, ior, sigma, front, b + 1, maxB, sky, wave);
            }
        }
        return Vector3.Scale(att, result);
    }

    // The GPU's rule for a tilted surface: a direction on the wrong side of the real surface (n faces the incoming ray;
    // a reflection belongs on its side, a refraction beyond it) is mirrored across that surface.
    private static Vector3 MirrorTo(Vector3 dir, Vector3 n, bool reflected)
    {
        float og = Vector3.Dot(dir, n);
        if (reflected ? og <= 0.0f : og >= 0.0f) dir = (dir - 2.0f * og * n).normalized;
        return dir;
    }

    // ------------------------------------------------------------------ E. limits
    private static void SectionE()
    {
        const string title = "E. Not covered by these checks: the limits of the model itself";
        Line();
        Line(title);
        Line(new string('-', title.Length));
        Line("  - Geometric optics only: no diffraction, interference or thin-film colors.");
        Line("  - 3 color channels (RGB), not a spectrum: dielectrics and metals use one index for all colors (A9); transmissive");
        Line("    gems split into 3 indices at 611 / 549 / 464 nm (G13 to G15), so their fire shows 3 colors, not a rainbow. No fluorescence.");
        Line("  - Unpolarized light: polarization is not carried from one reflection to the next (A8).");
        Line("  - Isotropic surfaces: no direction-dependent highlights (wood grain, brushed metal, fibrous surfaces).");
        Line("  - Metals are clean: no oxide or tarnish layer, no thin-film colors; n and k at 3 wavelengths only.");
        Line("  - Transmissive: frosted surfaces are single-scattering microfacets divided by their albedo (G6); scattering inside");
        Line("    is homogeneous (Henyey-Greenstein); bubbles and cracks are air, placed at random, never overlapping, at most 48 + 16");
        Line("    per object; one body at a time (no glass inside water). Ripples tilt the normal only (bump mapping): the outline");
        Line("    stays round and the waves cast no shadows on themselves. Gems are spheres, not cut stones; a gem's color split");
        Line("    makes each path carry one color, so gems show more color noise; a frosted gem's energy table uses its yellow index.");
        Line("    Light that reaches a surface through glass (caustics) or scatters inside a body reaches the lamp only by chance");
        Line("    paths: correct on average, but noisy. Frosted, scattering and inclusion looks are checked for energy, not against");
        Line("    an exact reference image.");
        Line("  - The inside of the material is an ideal rough diffuser (EON shape), not a scattering volume: no sideways light");
        Line("    spread under the surface, no sharp back-scatter (opposition) peak of powders such as chalk.");
        Line("  - The preset values are REPRESENTATIVE estimates, not measurements of real samples: the biggest uncertainty for how");
        Line("    real plaster or chalk looks. They are for visible light; the mouse sensor works at 850 nm, where reflectances differ.");
        Line("  - Light and sky are in relative units. Tone mapping and the Gamma color space change only the display, not the data.");
    }

    // ------------------------------------------------------------------ rendering rig
    private sealed class Rig : IDisposable
    {
        public readonly int W, H;
        private readonly GameObject _go;
        private readonly ML _ml;
        private readonly RenderTexture _src, _dst;
        private readonly Matrix4x4 _c2w, _invP;

        public Rig(int w, int h, Vector3 posUnits, Quaternion rot, float fov)
        {
            W = w; H = h;
            _go = new GameObject("Lighting validation camera") { hideFlags = HideFlags.HideAndDontSave };
            _go.transform.SetPositionAndRotation(posUnits, rot);
            Camera cam = _go.AddComponent<Camera>();
            cam.enabled = false;
            cam.fieldOfView = fov;
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 1000.0f;
            cam.aspect = w / (float)h;
            _ml = _go.AddComponent<ML>();
            _src = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            _src.Create();
            _dst = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            _dst.Create();
            _c2w = cam.cameraToWorldMatrix;
            _invP = cam.projectionMatrix.inverse;
        }

        public void Set(Action<SerializedObject> edit)
        {
            var so = new SerializedObject(_ml);
            edit(so);
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        // One call = one frame of the real renderer (MainLight.OnRenderImage -> CompuLight dispatch)
        public void Frames(int n)
        {
            var args = new object[] { _src, _dst };
            for (int i = 0; i < n; i++) RenderMethod.Invoke(_ml, args);
        }

        // The linear accumulation buffer (running average of all frames), before tone mapping
        public Vector4[] Read()
        {
            var acc = AccumField.GetValue(_ml) as RenderTexture;
            if (acc == null) throw new Exception("the renderer produced no image (status: " + new SerializedObject(_ml).FindProperty("status").stringValue + ")");
            if (SystemInfo.supportsAsyncGPUReadback)
            {
                AsyncGPUReadbackRequest req = AsyncGPUReadback.Request(acc, 0, TextureFormat.RGBAFloat);
                req.WaitForCompletion();
                if (req.hasError) throw new Exception("GPU readback failed");
                return req.GetData<Vector4>().ToArray();
            }
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = acc;
            var tex = new Texture2D(acc.width, acc.height, TextureFormat.RGBAFloat, false, true);
            tex.ReadPixels(new Rect(0, 0, acc.width, acc.height), 0, 0);
            tex.Apply(false);
            RenderTexture.active = prev;
            Color[] cols = tex.GetPixels();
            UnityEngine.Object.DestroyImmediate(tex);
            var res = new Vector4[cols.Length];
            for (int i = 0; i < cols.Length; i++) res[i] = cols[i];
            return res;
        }

        // The displayed image (after tone mapping) as PNG bytes, for previews
        public byte[] ReadDisplayPng()
        {
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = _dst;
            var tex = new Texture2D(_dst.width, _dst.height, TextureFormat.RGBAFloat, false, true);
            tex.ReadPixels(new Rect(0, 0, _dst.width, _dst.height), 0, 0);
            tex.Apply(false);
            RenderTexture.active = prev;
            Color[] cols = tex.GetPixels();
            UnityEngine.Object.DestroyImmediate(tex);
            var c32 = new Color32[cols.Length];
            for (int i = 0; i < cols.Length; i++) { Color c = cols[i]; c.a = 1.0f; c32[i] = c; }
            var png = new Texture2D(_dst.width, _dst.height, TextureFormat.RGBA32, false);
            png.SetPixels32(c32);
            png.Apply(false);
            byte[] bytes = png.EncodeToPNG();
            UnityEngine.Object.DestroyImmediate(png);
            return bytes;
        }

        // The camera ray through pixel coordinates (px, py), exactly as CompuLight builds it
        public void Ray(float px, float py, out Vector3 o, out Vector3 d)
        {
            Vector4 view = _invP * new Vector4(px / W * 2.0f - 1.0f, py / H * 2.0f - 1.0f, 0.0f, 1.0f);
            view /= view.w;
            d = ((Vector3)(_c2w * new Vector4(view.x, view.y, view.z, 0.0f))).normalized;
            o = _c2w.GetColumn(3);
        }

        public void Dispose()
        {
            UnityEngine.Object.DestroyImmediate(_go);
            _src.Release();
            _dst.Release();
        }
    }

    private static Rig SphereRig(MB mat, MD ground, Action<SerializedObject> extra)
    {
        var rig = new Rig(SphereRes, SphereRes, SphereCam, Quaternion.identity, SphereFov);
        rig.Set(so =>
        {
            Base(so, ground);
            so.FindProperty("layout").enumValueIndex = 2;   // Custom
            SerializedProperty list = so.FindProperty("customSpheres");
            list.arraySize = 1;
            SerializedProperty e = list.GetArrayElementAtIndex(0);
            e.FindPropertyRelative("name").stringValue = "Validation sphere";
            e.FindPropertyRelative("centerMM").vector3Value = SphereCenter / MmToUnit;
            e.FindPropertyRelative("radiusMM").floatValue = SphereRadius / MmToUnit;
            e.FindPropertyRelative("material").objectReferenceValue = mat;
            so.FindProperty("groundEnabled").boolValue = false;
            so.FindProperty("lightEnabled").boolValue = false;
            so.FindProperty("skyIntensity").floatValue = 0.0f;
            extra(so);
        });
        return rig;
    }

    private static void Base(SerializedObject so, MD ground)
    {
        so.FindProperty("lightingShader").objectReferenceValue = _shader;
        so.FindProperty("groundMaterial").objectReferenceValue = ground;
        so.FindProperty("groundCheckerMaterial").objectReferenceValue = null;
        so.FindProperty("groundCheckerMM").floatValue = 0.0f;
        so.FindProperty("viewMode").enumValueIndex = 0;
        so.FindProperty("furnaceTest").boolValue = false;
        so.FindProperty("furnaceWhiteAlbedo").boolValue = true;
        so.FindProperty("maxFrames").intValue = 0;
        so.FindProperty("toneMapping").enumValueIndex = 2;   // None
        so.FindProperty("exposure").floatValue = 1.0f;
        so.FindProperty("fireflyClamp").floatValue = 0.0f;
    }

    private static void NoSpheres(SerializedObject so)
    {
        so.FindProperty("layout").enumValueIndex = 2;   // Custom, empty list
        so.FindProperty("customSpheres").arraySize = 0;
    }

    private static void Mode(SerializedObject so, int viewMode) { so.FindProperty("viewMode").enumValueIndex = viewMode; }

    private static void Samples(SerializedObject so, int perFrame, int bounces)
    {
        so.FindProperty("samplesPerFrame").intValue = perFrame;
        so.FindProperty("maxBounces").intValue = bounces;
    }

    private static void Furnace(SerializedObject so, bool white)
    {
        so.FindProperty("furnaceTest").boolValue = true;
        so.FindProperty("furnaceWhiteAlbedo").boolValue = white;
    }

    // ------------------------------------------------------------------ comparison helpers
    private struct Stats { public int N; public double MeanAbs, MaxAbs, Rms, Bias, MeanGpu, MeanExp, SE; }

    private static Vector4 Px(Vector4[] img, int w, int h, int x, int y) { return img[(_flipY ? h - 1 - y : y) * w + x]; }

    // Shorthand when the model depends only on the view angle and the normal
    private static Stats Compare(Rig rig, Vector4[] img, int S, Func<double, Vector3, Vector3> value, int channels, double minMu)
    {
        return CompareSphere(rig, img, S, (o, d, nrm, mu) => value(mu, nrm), channels, minMu);
    }

    // GPU sphere pixels vs a model: value(ray origin, ray direction, normal, cos view angle) averaged over S x S points per
    // pixel. Only pixels fully on the sphere, with cos(view angle) >= minMu at every point, are used. Every sphere check uses it.
    // only >= 0: compare that one color channel alone (channels is then ignored).
    private static Stats CompareSphere(Rig rig, Vector4[] img, int S, Func<Vector3, Vector3, Vector3, double, Vector3> value, int channels, double minMu, int only = -1)
    {
        double sumAbs = 0.0, sumErr = 0.0, sumErr2 = 0.0, sumGpu = 0.0, sumExp = 0.0, maxAbs = 0.0;
        int n = 0, pixels = 0;
        for (int y = 0; y < rig.H; y++)
            for (int x = 0; x < rig.W; x++)
            {
                Vector3 exp = Vector3.zero;
                bool ok = true;
                for (int i = 0; i < S && ok; i++)
                    for (int j = 0; j < S && ok; j++)
                    {
                        Vector3 o, d, nrm;
                        rig.Ray(x + (i + 0.5f) / S, y + (j + 0.5f) / S, out o, out d);
                        if (!HitSphere(o, d, SphereCenter, SphereRadius, out nrm)) { ok = false; break; }
                        double mu = Vector3.Dot(-d, nrm);
                        if (mu < minMu) { ok = false; break; }
                        exp += value(o, d, nrm, mu);
                    }
                if (!ok) continue;
                exp /= S * S;
                pixels++;
                Vector4 g = Px(img, rig.W, rig.H, x, y);
                for (int c = only >= 0 ? only : 0; c < (only >= 0 ? only + 1 : channels); c++)
                {
                    double err = g[c] - exp[c];
                    n++;
                    sumAbs += Math.Abs(err); sumErr += err; sumErr2 += err * err; sumGpu += g[c]; sumExp += exp[c];
                    maxAbs = Math.Max(maxAbs, Math.Abs(err));
                }
            }
        var s = new Stats { N = pixels };
        if (n == 0) return s;
        s.MeanAbs = sumAbs / n; s.MaxAbs = maxAbs; s.Rms = Math.Sqrt(sumErr2 / n); s.Bias = sumErr / n;
        s.MeanGpu = sumGpu / n; s.MeanExp = sumExp / n; s.SE = s.Rms / Math.Sqrt(pixels);
        return s;
    }

    private static bool HitSphere(Vector3 o, Vector3 d, Vector3 c, float r, out Vector3 n)
    {
        n = Vector3.zero;
        Vector3 oc = o - c;
        float b = Vector3.Dot(oc, d), cc = oc.sqrMagnitude - r * r, disc = b * b - cc;
        if (disc < 0.0f) return false;
        float t = -b - Mathf.Sqrt(disc);
        if (t <= 1e-4f) return false;
        n = (o + t * d - c) / r;
        return true;
    }

    // Light from the sphere light reaching ground point p (normal +y), seen from direction v (world, toward the viewer),
    // integrated over the light's cone with n x n stratified directions. Radiance = Le * (ispec + BodyFactor(rho) * idiff).
    private static void LightIntegral(DT t, Vector3 p, Vector3 v, Vector3 lc, float lr, int n, out double ispec, out double idiff)
    {
        ispec = 0.0; idiff = 0.0;
        double dx = lc.x - p.x, dy = lc.y - p.y, dz = lc.z - p.z;
        double d2 = dx * dx + dy * dy + dz * dz, r2 = (double)lr * lr;
        if (d2 <= r2) return;
        double sin2 = r2 / d2, omc = sin2 / (1.0 + Math.Sqrt(1.0 - sin2));
        double dl = Math.Sqrt(d2), wx = dx / dl, wy = dy / dl, wz = dz / dl;
        double ax = Math.Abs(wx) < 0.9 ? 1.0 : 0.0, ay = 1.0 - ax;           // helper axis, not parallel to w
        double t1x = ay * wz, t1y = -ax * wz, t1z = ax * wy - ay * wx;      // cross(a, w)
        double tl = Math.Sqrt(t1x * t1x + t1y * t1y + t1z * t1z);
        t1x /= tl; t1y /= tl; t1z /= tl;
        double t2x = wy * t1z - wz * t1y, t2y = wz * t1x - wx * t1z, t2z = wx * t1y - wy * t1x;   // cross(w, t1)
        double vx = v.x, vy = v.z, vz = v.y;   // ground frame: local z = world +y (a permutation keeps all dot products)
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double cosT = 1.0 - (i + 0.5) / n * omc;
                double sinT = Math.Sqrt(Math.Max(1.0 - cosT * cosT, 0.0));
                double ph = 2.0 * Math.PI * (j + 0.5) / n, c = sinT * Math.Cos(ph), s = sinT * Math.Sin(ph);
                double lx = t1x * c + t2x * s + wx * cosT, ly = t1z * c + t2z * s + wz * cosT, lz = t1y * c + t2y * s + wy * cosT;
                if (lz <= 0.0) continue;
                double sp, df;
                t.Eval(vx, vy, vz, lx, ly, lz, out sp, out df);
                ispec += sp * lz;
                idiff += df * lz;
            }
        double scale = 2.0 * Math.PI * omc / (n * n);   // uniform over the cone: 1 / pdf = 2 pi (1 - cos max)
        ispec *= scale;
        idiff *= scale;
    }

    // G(mu) = (1 - Es(mu)) * DiffuseShape(mu) on 257 points: diffuse reflectance = BodyFactor(rho) * G(mu)
    private static double[] DiffuseTable(DT t)
    {
        var g = new double[257];
        for (int k = 0; k <= 256; k++)
        {
            double mu = k / 256.0;
            g[k] = (1.0 - t.SpecularAlbedoAt(mu)) * t.DiffuseShape(mu);
        }
        return g;
    }

    private static double Lookup(double[] g, double mu)
    {
        double x = Math.Max(0.0, Math.Min(1.0, mu)) * (g.Length - 1);
        int i = Math.Min((int)x, g.Length - 2);
        double f = x - i;
        return g[i] * (1.0 - f) + g[i + 1] * f;
    }

    private static Vector3 CenterMean(Rig rig, Vector4[] img, int half)
    {
        Vector3 s = Vector3.zero;
        int n = 0;
        for (int y = rig.H / 2 - half; y <= rig.H / 2 + half; y++)
            for (int x = rig.W / 2 - half; x <= rig.W / 2 + half; x++)
            {
                Vector4 p = Px(img, rig.W, rig.H, x, y);
                s += new Vector3(p.x, p.y, p.z);
                n++;
            }
        return s / n;
    }

    // Albedo of the rough diffuse body: integral over mu_i of the closed-form azimuthal integral (exact even at grazing)
    private static double EonAlbedo1D(double muO, double r, int n)
    {
        double sum = 0.0;
        for (int k = 0; k < n; k++)
        {
            double mi = (k + 0.5) / n;
            sum += MM.EonAzimuthal(muO, mi, r) * mi;
        }
        return sum / n;
    }

    // The same azimuthal integral done directly over phi with the EON formula itself (checks the closed form)
    private static double EonAzimuthalDirect(double muO, double muI, double r, int n)
    {
        double vx = Math.Sqrt(Math.Max(1.0 - muO * muO, 0.0)), sI = Math.Sqrt(Math.Max(1.0 - muI * muI, 0.0)), sum = 0.0;
        for (int j = 0; j < n; j++)
        {
            double ph = 2.0 * Math.PI * (j + 0.5) / n;
            sum += MM.EonWhite(vx, 0.0, muO, sI * Math.Cos(ph), sI * Math.Sin(ph), muI, r);
        }
        return sum * 2.0 * Math.PI / n;
    }

    private static double Slope(List<double> x, List<double> y)
    {
        double mx = 0.0, my = 0.0;
        int n = x.Count;
        for (int i = 0; i < n; i++) { mx += Math.Log(x[i]); my += Math.Log(y[i]); }
        mx /= n; my /= n;
        double sxy = 0.0, sxx = 0.0;
        for (int i = 0; i < n; i++)
        {
            double dx = Math.Log(x[i]) - mx;
            sxy += dx * (Math.Log(y[i]) - my);
            sxx += dx * dx;
        }
        return sxy / sxx;
    }

    private static void RandomDir(System.Random rng, out double x, out double y, out double z)
    {
        z = Math.Max(rng.NextDouble(), 1e-4);
        double r = Math.Sqrt(Math.Max(1.0 - z * z, 0.0)), ph = 2.0 * Math.PI * rng.NextDouble();
        x = r * Math.Cos(ph);
        y = r * Math.Sin(ph);
    }

    private static Vector3 Vec(double v) { float f = (float)v; return new Vector3(f, f, f); }
    private static string Deg(double mu) { return (Math.Acos(Math.Max(-1.0, Math.Min(1.0, mu))) * 180.0 / Math.PI).ToString("F1"); }

    // ------------------------------------------------------------------ report helpers
    private static void Line(string s = "") { _r.AppendLine(s); }

    private static void Check(string name, bool ok, string detail)
    {
        if (ok) _pass++; else _fail++;
        _r.AppendLine((ok ? "  PASS  " : "  FAIL  ") + name + ": " + detail);
    }

    private static void Info(string name, string detail) { _r.AppendLine("  INFO  " + name + ": " + detail); }

    private static void Block(string title, Action body)
    {
        Line();
        Line(title);
        Line(new string('-', title.Length));
        try { body(); }
        catch (Exception e)
        {
            Exception inner = e.InnerException ?? e;
            _fail++;
            Line("  FAIL  section stopped by an error: " + inner.GetType().Name + ": " + inner.Message);
            Debug.LogException(inner);
        }
    }

    private static T Find<T>(string name) where T : UnityEngine.Object
    {
        foreach (string g in AssetDatabase.FindAssets(name + " t:" + typeof(T).Name))
        {
            string p = AssetDatabase.GUIDToAssetPath(g);
            if (Path.GetFileNameWithoutExtension(p) == name) return AssetDatabase.LoadAssetAtPath<T>(p);
        }
        return null;
    }

    private static string ReportFolder()
    {
        foreach (string g in AssetDatabase.FindAssets("Validate_LIGHTING_SIMULATION_0 t:MonoScript"))
        {
            string p = AssetDatabase.GUIDToAssetPath(g);
            if (Path.GetFileNameWithoutExtension(p) != "Validate_LIGHTING_SIMULATION_0") continue;
            string dir = Path.GetDirectoryName(p).Replace('\\', '/');   // .../Validation/Editor
            return dir.EndsWith("/Editor") ? dir.Substring(0, dir.Length - "/Editor".Length) : dir;
        }
        return "Assets";
    }
}
