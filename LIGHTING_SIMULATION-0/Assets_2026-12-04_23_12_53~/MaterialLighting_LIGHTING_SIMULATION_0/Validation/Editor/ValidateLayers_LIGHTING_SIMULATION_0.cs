using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using MM = MaterialMath_LIGHTING_SIMULATION_0;
using DT = DielectricTables_LIGHTING_SIMULATION_0;
using MD = MaterialDielectric_LIGHTING_SIMULATION_0;
using MB = MaterialBase_LIGHTING_SIMULATION_0;
using MC = MaterialConductor_LIGHTING_SIMULATION_0;
using MT = MaterialTransmissive_LIGHTING_SIMULATION_0;
using AM = AnisoMath_LIGHTING_SIMULATION_0;
using AT = AnisoTables_LIGHTING_SIMULATION_0;
using SM = SheenMath_LIGHTING_SIMULATION_0;
using SL = SheenModel_LIGHTING_SIMULATION_0;
using TF = ThinFilm_LIGHTING_SIMULATION_0;
using SS = SubsurfaceMath_LIGHTING_SIMULATION_0;

// Validate_LIGHTING_SIMULATION_0, sections I to L: the last four capabilities.
//   I. Anisotropy (brushed / lathe-turned metal, fiber grain)   J. Sheen (satin, velvet, fabric)
//   K. Thin film (oil slick, soap bubble)                         L. Subsurface (skin, wax, marble)
// Same rules as sections A to H: the real renderer on small test scenes, compared with C# references in double precision.
// Separate entry: Lighting Simulation > Render Layers Preview (or -executeMethod Validate_LIGHTING_SIMULATION_0.LayerPreviewBatch).
public static partial class Validate_LIGHTING_SIMULATION_0
{
    private static readonly string[] LayerPresets = { "Conductor_BrushedSteel", "Conductor_BrushedAluminum", "Dielectric_Satin", "Dielectric_Velvet",
                                                      "Dielectric_WovenCotton", "Dielectric_OilSlick", "Transmissive_SoapBubble", "Transmissive_Skin",
                                                      "Transmissive_CandleWax", "Transmissive_Marble" };
    private static readonly Vector3 GradZen = new Vector3(0.2f, 0.4f, 0.9f), GradHor = new Vector3(1.0f, 1.0f, 1.0f), GradBelow = new Vector3(0.1f, 0.1f, 0.1f);

    private static Vector3 GradSky(Vector3 d) { return d.y < 0.0f ? GradBelow : Vector3.Lerp(GradHor, GradZen, Mathf.Sqrt(Mathf.Clamp01(d.y))); }

    // ------------------------------------------------------------------ entry points
    // Sections B (it finds the row order of the GPU readback) and I to L only, for a quicker run:
    // Lighting Simulation > Run Layers Validation (I to L), or -executeMethod Validate_LIGHTING_SIMULATION_0.RunLayersBatch.
    // Report: ValidationReportLayers_LIGHTING_SIMULATION_0.txt in the Validation folder.
    [MenuItem("Lighting Simulation/Run Layers Validation (I to L)")]
    public static void RunLayersMenu()
    {
        string path = RunLayers();
        var report = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
        if (report != null) { Selection.activeObject = report; EditorGUIUtility.PingObject(report); }
    }

    public static void RunLayersBatch()
    {
        int code = 3;
        try { RunLayers(); code = _fail == 0 ? 0 : 2; }
        catch (Exception e) { Debug.LogException(e); }
        EditorApplication.Exit(code);
    }

    public static string RunLayers()
    {
        _r = new StringBuilder();
        _pass = 0; _fail = 0; _flipY = false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Line("LIGHTING_SIMULATION_0 - accuracy validation, sections B and I to L (Anisotropy, Sheen, Thin film, Subsurface)");
        Line("Date " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + ", Unity " + Application.unityVersion + ", GPU " + SystemInfo.graphicsDeviceName + " (" + SystemInfo.graphicsDeviceType + ")");
        Line("PASS / FAIL = a check with a tolerance. INFO = a number worth knowing, no tolerance. Reflectance 1 = 100 %.");
        _shader = Find<ComputeShader>("CompuLight_LIGHTING_SIMULATION_0");
        MD chalk = Find<MD>("Dielectric_Chalk"), groundLight = Find<MD>("Dielectric_Ground_Light");
        if (_shader == null || chalk == null || groundLight == null)
        {
            _fail++;
            Line("ERROR: CompuLight_LIGHTING_SIMULATION_0.compute, Dielectric_Chalk or Dielectric_Ground_Light was not found.");
        }
        else
        {
            Block("B. GPU vs C#: deterministic views of a sphere", () => SectionB(chalk, groundLight));
            Block("I. Anisotropy (brushed and lathe-turned metal, fiber grain)", () => SectionI(groundLight));
            Block("J. Sheen (satin, velvet, fabric)", () => SectionJ(groundLight));
            Block("K. Thin film (oil slick, soap bubble)", () => SectionK(groundLight));
            Block("L. Subsurface (skin, wax, marble)", () => SectionL(groundLight));
        }
        Line();
        Line(string.Format("RESULT: {0} passed, {1} failed ({2:F0} s)", _pass, _fail, watch.Elapsed.TotalSeconds));
        string path = ReportFolder() + "/ValidationReportLayers_LIGHTING_SIMULATION_0.txt";
        System.IO.File.WriteAllText(path, _r.ToString());
        AssetDatabase.ImportAsset(path);
        Debug.Log(string.Format("Lighting simulation validation (layers): {0} passed, {1} failed. Report: {2}\n\n{3}", _pass, _fail, path, _r));
        return path;
    }

    [MenuItem("Lighting Simulation/Render Layers Preview")]
    public static void LayerPreviewMenu()
    {
        string path = RenderLayerPreview();
        var image = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (image != null) { Selection.activeObject = image; EditorGUIUtility.PingObject(image); }
    }

    public static void LayerPreviewBatch()
    {
        int code = 3;
        try { RenderLayerPreview(); code = 0; }
        catch (Exception e) { Debug.LogException(e); }
        EditorApplication.Exit(code);
    }

    // The ten presets of sections I to L in two staggered rows of five (LayerPresets order: first five in front, from the left),
    // on a plain ground under a dim sky, lit by a large soft sphere light (a small bright lamp is found only by chance from
    // inside subsurface bodies and shows as speckles). Spheres 2 cm across, 64 bounces, 8192 samples per pixel.
    // Writes LayerPreview_LIGHTING_SIMULATION_0.png.
    public static string RenderLayerPreview()
    {
        _shader = Find<ComputeShader>("CompuLight_LIGHTING_SIMULATION_0");
        var mats = new List<MB>();
        foreach (string p in LayerPresets) mats.Add(FindMaterial(p));
        if (_shader == null || mats.Contains(null)) throw new Exception("compute shader or layer preset assets not found");
        string path = ReportFolder() + "/LayerPreview_LIGHTING_SIMULATION_0.png";
        using (var rig = new Rig(960, 480, new Vector3(0.0f, 9.5f, -3.5f), Quaternion.LookRotation(new Vector3(0.0f, -8.8f, 12.3f)), 28.0f))
        {
            rig.Set(so =>
            {
                Base(so, null);
                so.FindProperty("layout").enumValueIndex = 2;   // Custom
                SerializedProperty list = so.FindProperty("customSpheres");
                list.arraySize = mats.Count;
                for (int i = 0; i < mats.Count; i++)
                {
                    int row = i / 5, col = i % 5;
                    SerializedProperty e = list.GetArrayElementAtIndex(i);
                    e.FindPropertyRelative("name").stringValue = LayerPresets[i];
                    e.FindPropertyRelative("centerMM").vector3Value = new Vector3((col - 2) * 25.0f + (row == 0 ? -6.0f : 6.0f), 10.0f, 72.0f + row * 36.0f);
                    e.FindPropertyRelative("radiusMM").floatValue = 10.0f;
                    e.FindPropertyRelative("material").objectReferenceValue = mats[i];
                }
                so.FindProperty("groundEnabled").boolValue = true;
                so.FindProperty("groundHeightMM").floatValue = 0.0f;
                so.FindProperty("lightEnabled").boolValue = true;
                so.FindProperty("lightPositionMM").vector3Value = new Vector3(-60.0f, 250.0f, 40.0f);
                so.FindProperty("lightRadiusMM").floatValue = 100.0f;
                so.FindProperty("lightColor").colorValue = Color.white;
                so.FindProperty("lightRadiance").floatValue = 5.5f;
                so.FindProperty("skyIntensity").floatValue = 0.35f;
                so.FindProperty("toneMapping").enumValueIndex = 0;   // ACES, as in the viewer
                Samples(so, 8, 64);
            });
            rig.Frames(1024);
            System.IO.File.WriteAllBytes(path, rig.ReadDisplayPng());
        }
        AssetDatabase.ImportAsset(path);
        return path;
    }

    // ------------------------------------------------------------------ helpers
    // Like CompareSphere, on every stride-th pixel only (for expensive references), S x S points per pixel
    private static Stats CompareSphereSubset(Rig rig, Vector4[] img, int stride, int S, Func<Vector3, Vector3, Vector3, Vector3> value, int channels, out List<Vector3> gpuPixels, out List<Vector3> refPixels)
    {
        gpuPixels = new List<Vector3>();
        refPixels = new List<Vector3>();
        double sumErr = 0.0, sumErr2 = 0.0, sumGpu = 0.0, sumExp = 0.0, maxAbs = 0.0, sumAbs = 0.0;
        int n = 0, pixels = 0;
        for (int y = 0; y < rig.H; y += stride)
            for (int x = 0; x < rig.W; x += stride)
            {
                Vector3 exp = Vector3.zero;
                bool ok = true;
                for (int i = 0; i < S && ok; i++)
                    for (int j = 0; j < S && ok; j++)
                    {
                        Vector3 o, d, nrm;
                        rig.Ray(x + (i + 0.5f) / S, y + (j + 0.5f) / S, out o, out d);
                        if (!HitSphere(o, d, SphereCenter, SphereRadius, out nrm)) { ok = false; break; }
                        exp += value(o, d, nrm);
                    }
                if (!ok) continue;
                exp /= S * S;
                pixels++;
                Vector4 g = Px(img, rig.W, rig.H, x, y);
                gpuPixels.Add(new Vector3(g.x, g.y, g.z));
                refPixels.Add(exp);
                for (int c = 0; c < channels; c++)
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

    private static double RmsTo(List<Vector3> a, List<Vector3> b, int channels)
    {
        double s = 0.0;
        for (int i = 0; i < a.Count; i++)
            for (int c = 0; c < channels; c++) { double e = a[i][c] - b[i][c]; s += e * e; }
        return Math.Sqrt(s / Math.Max(a.Count * channels, 1));
    }

    private static string StatLine(Stats s, string what)
    {
        return string.Format("{0} pixels: GPU mean {1:F5}, {6} {2:F5}, difference {3:+0.00000;-0.00000} (noise {4:F5}), per-pixel spread {5:F4}",
                             s.N, s.MeanGpu, s.MeanExp, s.Bias, s.SE, s.Rms, what);
    }

    private static bool SameGpuData(MB a, MB b)
    {
        var ga = new MB.Gpu();
        var gb = new MB.Gpu();
        var ta = new float[MB.TableFloatsPerMaterial];
        var tb = new float[MB.TableFloatsPerMaterial];
        a.WriteGpu(ref ga, ta, 0);
        b.WriteGpu(ref gb, tb, 0);
        bool same = ga.Equals(gb);
        for (int i = 0; i < ta.Length; i++) same &= ta[i] == tb[i];
        return same;
    }

    private static void RandomDirFull(System.Random rng, out double x, out double y, out double z)
    {
        z = 2.0 * rng.NextDouble() - 1.0;
        double r = Math.Sqrt(Math.Max(1.0 - z * z, 0.0)), ph = 2.0 * Math.PI * rng.NextDouble();
        x = r * Math.Cos(ph);
        y = r * Math.Sin(ph);
    }

    // ------------------------------------------------------------------ I. anisotropy
    private static void SectionI(MD ground)
    {
        var made = new List<UnityEngine.Object>();
        try { SectionIChecks(ground, made); }
        finally { foreach (UnityEngine.Object o in made) if (o != null) UnityEngine.Object.DestroyImmediate(o); }
    }

    private static void SectionIChecks(MD ground, List<UnityEngine.Object> made)
    {
        // I0 the ten new presets load with their capabilities on; amount 0 switches anisotropy off (the GPU receives exactly the base's data)
        var sb0 = new StringBuilder();
        bool presetsOn = true;
        foreach (string p in LayerPresets)
        {
            MB m = FindMaterial(p);
            if (m == null) { presetsOn = false; sb0.Append(p + " not found; "); continue; }
            presetsOn &= m.CapabilityFlags != 0;
            sb0.AppendFormat("{0}: {1}; ", p.Substring(p.IndexOf('_') + 1), CapLabel(m));
        }
        MC plain = MakeConductor(GoldN, GoldK, 0.4f);
        MC zero = MakeConductor(GoldN, GoldK, 0.4f);
        made.Add(plain);
        made.Add(zero);
        zero.SetAnisotropy(true, 0.0f, MB.GrainMode.CirclesAroundAxis, Vector3.up, 0.0f);
        bool same0 = SameGpuData(plain, zero);
        Check("I0 the ten new presets load with their capabilities on; anisotropy amount 0 sends the GPU exactly the plain metal's record and tables",
              presetsOn && zero.CapabilityFlags == 0 && same0, sb0 + string.Format("amount 0: flags {0}, identical {1}", zero.CapabilityFlags, same0 ? "yes" : "no"));

        // I1 reciprocity of the anisotropic models (C# twins): random direction pairs at random azimuths from the grain
        var dt = new DT();
        dt.Compute(0.5, 1.5, true, true, 0.4);
        var ad = new AT();
        ad.Compute(0.5, AM.Aspect(0.9), true, 1.5, true, true);
        var ac = new AT();
        ac.Compute(0.3, AM.Aspect(1.0), false, 1.5, true, true);
        double[] gn = { GoldN.x, GoldN.y, GoldN.z }, gk = { GoldK.x, GoldK.y, GoldK.z }, ms = { 0.3, 0.2, 0.1 };
        var rr = new System.Random(31);
        var f1 = new double[3];
        var f2 = new double[3];
        double worst1 = 0.0;
        for (int i = 0; i < 20000; i++)
        {
            double vx, vy, vz, lx, ly, lz, s1, d1, s2, d2;
            RandomDir(rr, out vx, out vy, out vz);
            RandomDir(rr, out lx, out ly, out lz);
            ad.EvalDielectric(dt, vx, vy, vz, lx, ly, lz, out s1, out d1);
            ad.EvalDielectric(dt, lx, ly, lz, vx, vy, vz, out s2, out d2);
            worst1 = Math.Max(worst1, Math.Abs(s1 - s2) / Math.Max(Math.Abs(s1), 1e-12));
            worst1 = Math.Max(worst1, Math.Abs(d1 - d2) / Math.Max(Math.Abs(d1), 1e-12));
            ac.EvalConductor(gn, gk, ms, vx, vy, vz, lx, ly, lz, false, f1);
            ac.EvalConductor(gn, gk, ms, lx, ly, lz, vx, vy, vz, false, f2);
            for (int c = 0; c < 3; c++) worst1 = Math.Max(worst1, Math.Abs(f1[c] - f2[c]) / Math.Max(Math.Abs(f1[c]), 1e-12));
        }
        Check("I1 anisotropic BRDFs are reciprocal (light and view swapped), dielectric and metal, grain at any azimuth", worst1 < 1e-9,
              string.Format("largest relative difference {0:E1} over 20000 direction pairs", worst1));

        // I3 the 2D table E1 (visible-normal sampling) against an independent quadrature over the microfacet slopes
        double worst3 = 0.0;
        var sb3 = new StringBuilder();
        foreach (int k in new[] { 31, 16, 8, 3 })
            foreach (int j in new[] { 0, 3, 7 })
            {
                double mu = MM.TableMu(k), phi = j / 7.0 * 0.5 * Math.PI, s = Math.Sqrt(1.0 - mu * mu);
                double e = SlopeQuadratureE1(s * Math.Cos(phi), s * Math.Sin(phi), mu, ac.AlphaX, ac.AlphaY, 1200);
                double diff = ac.E1[j][k] - e;
                worst3 = Math.Max(worst3, Math.Abs(diff));
                if (j == 7 || k == 3) sb3.AppendFormat("{0:F0} deg / az {1:F0}: table {2:F4}, quadrature {3:F4}; ", Math.Acos(mu) * 180.0 / Math.PI, phi * 180.0 / Math.PI, ac.E1[j][k], e);
            }
        Check("I3 anisotropic energy table E1 (64 x 64 visible normals) vs an independent quadrature over microfacet slopes (alpha 0.028 / 0.285)",
              worst3 < 2e-3, sb3 + string.Format("largest difference {0:F5}", worst3));

        // I2 GPU white furnace: anisotropic surfaces keep all the light (2D energy tables, sampling, grain frame)
        var cases = new List<KeyValuePair<string, MB>>();
        MC a1 = MakeConductor(GoldN, GoldK, 0.5f);
        a1.SetAnisotropy(true, 1.0f, MB.GrainMode.CirclesAroundAxis, Vector3.up, 0.0f);
        MC a2 = MakeConductor(GoldN, GoldK, 0.2f);
        a2.SetAnisotropy(true, 0.9f, MB.GrainMode.LinesTowardAxis, Vector3.up, 30.0f);
        MD a3 = MakeDielectric(new Color(0.8f, 0.8f, 0.8f, 1.0f), 0.4f, 1.5f, 0.0f);
        a3.SetAnisotropy(true, 0.9f, MB.GrainMode.FixedDirection, new Vector3(1.0f, 0.0f, 0.0f), 0.0f);
        made.Add(a1); made.Add(a2); made.Add(a3);

        // I6 / I7 deterministic GPU views of the first sphere: the grain direction (as a color), and the anisotropic energy table
        // read toward the viewer with both roughness values, against the C# twin pixel by pixel
        {
            AT at1 = a1.AnisoData;
            Func<Vector3, double[]> frame = nrm =>
            {
                double tx, ty, tz, bx, by, bz;
                AM.ShadingFrame(nrm.x, nrm.y, nrm.z, nrm.x, nrm.y, nrm.z, 0, 1, 0, 0, 1, 0, out tx, out ty, out tz, out bx, out by, out bz);
                return new[] { tx, ty, tz, bx, by, bz };
            };
            using (var rig = SphereRig(a1, ground, so => { Mode(so, 7); Samples(so, 16, 1); }))
            {
                rig.Frames(16);
                Stats s = Compare(rig, rig.Read(), 4, (mu, nrm) =>
                {
                    double[] f = frame(nrm);
                    return new Vector3((float)(0.5 + 0.5 * f[0]), (float)(0.5 + 0.5 * f[1]), (float)(0.5 + 0.5 * f[2]));
                }, 3, 0.3);
                Check("I6 GPU grain direction (circles around the vertical axis, Grain Direction view) vs C#", s.N > 1000 && s.MaxAbs < 0.02,
                      string.Format("{0} pixels x 3 components, largest error {1:F5}, mean {2:F6}", s.N, s.MaxAbs, s.MeanAbs));
            }
            using (var rig = SphereRig(a1, ground, so => { Mode(so, 8); Samples(so, 16, 1); }))
            {
                rig.Frames(16);
                Stats s = CompareSphere(rig, rig.Read(), 4, (o, d, nrm, mu) =>
                {
                    double[] f = frame(nrm);
                    double vx = -(d.x * f[0] + d.y * f[1] + d.z * f[2]), vy = -(d.x * f[3] + d.y * f[4] + d.z * f[5]), vz = mu;
                    return new Vector3((float)AT.LookupDir(at1.E1, vx, vy, vz), (float)at1.AlphaX, (float)at1.AlphaY);
                }, 3, 0.3);
                Check("I7 GPU anisotropic energy table read toward the viewer, and both roughness values (Grain Energy view), vs C#", s.N > 1000 && s.MaxAbs < 3e-3,
                      string.Format("{0} pixels x 3 values, largest error {1:F5}, mean {2:F6}", s.N, s.MaxAbs, s.MeanAbs));
            }
        }

        cases.Add(new KeyValuePair<string, MB>("metal (F = 1), roughness 0.5, amount 1, circles", a1));
        cases.Add(new KeyValuePair<string, MB>("metal (F = 1), roughness 0.2, amount 0.9, meridians turned 30 deg", a2));
        cases.Add(new KeyValuePair<string, MB>("white dielectric, roughness 0.4, amount 0.9, fixed direction", a3));
        foreach (var fc in cases)
        {
            using (var rig = SphereRig(fc.Value, ground, so => { Furnace(so, true); Samples(so, 32, 1); }))
            {
                rig.Frames(32);
                Stats s = Compare(rig, rig.Read(), 4, (mu, nrm) => Vec(1.0), 1, 0.0);
                Check("I2 white furnace, anisotropic " + fc.Key + ": keeps all the light", s.N > 1000 && Math.Abs(s.Bias) < Math.Max(2e-3, 4.0 * s.SE),
                      string.Format("{0} pixels at 1024 samples: GPU mean {1:F5}, expected 1, difference {2:+0.00000;-0.00000} (noise {3:F5})", s.N, s.MeanGpu, s.Bias, s.SE));
            }
        }

        // I4 brushed gold (roughness 0.3, amount 0.9, circles around the vertical axis) under a sky that changes with direction:
        // GPU vs the C# twin (light integral at every point), and every pixel closer to the twin than to the grain turned 90 deg
        MC gold = MakeConductor(GoldN, GoldK, 0.3f);
        made.Add(gold);
        gold.SetAnisotropy(true, 0.9f, MB.GrainMode.CirclesAroundAxis, Vector3.up, 0.0f);
        {
            AT at = gold.AnisoData;
            double[] msc = gold.AnisoMsColor;
            using (var rig = SphereRig(gold, ground, so => { GradientSky(so, GradZen, GradHor, GradBelow); Samples(so, 32, 1); }))
            {
                rig.Frames(32);
                Vector4[] img = rig.Read();
                List<Vector3> gpu, twin, gpu2, turned;
                Stats s = CompareSphereSubset(rig, img, 2, 2, (o, d, nrm) => AnisoSkyTwin(at, gn, gk, msc, d, nrm, 0.0, 16), 3, out gpu, out twin);
                CompareSphereSubset(rig, img, 2, 2, (o, d, nrm) => AnisoSkyTwin(at, gn, gk, msc, d, nrm, 0.5 * Math.PI, 16), 3, out gpu2, out turned);
                double toTwin = RmsTo(gpu, twin, 3), toTurned = RmsTo(gpu, turned, 3);
                Check("I4 brushed gold under a sky that changes with direction: GPU vs C# twin (mean), and every pixel closer to the twin than to the grain turned 90 deg",
                      s.N > 300 && Math.Abs(s.Bias) < Math.Max(0.005, 4.0 * s.SE) && toTwin < 0.7 * toTurned,
                      StatLine(s, "twin") + string.Format("; per-pixel spread to the twin {0:F4}, to the turned grain {1:F4}", toTwin, toTurned));
            }
        }

        // I5 the grain field: unit length, on the surface, along the circles of latitude (mode 0), continuous away from the poles
        var tr = new System.Random(5);
        double worstOrtho = 0.0, worstJump = 0.0;
        int poles = 0;
        for (int i = 0; i < 20000; i++)
        {
            double x, y, z;
            RandomDirFull(tr, out x, out y, out z);
            double tx, ty, tz, bx, by, bz;
            if (!AM.ShadingFrame(x, y, z, x, y, z, 0, 1, 0, 0, 1, 0, out tx, out ty, out tz, out bx, out by, out bz)) { poles++; continue; }
            worstOrtho = Math.Max(worstOrtho, Math.Abs(tx * tx + ty * ty + tz * tz - 1.0));
            worstOrtho = Math.Max(worstOrtho, Math.Abs(tx * x + ty * y + tz * z));
            worstOrtho = Math.Max(worstOrtho, Math.Abs(ty));   // along a circle of latitude: no vertical part
            if (Math.Abs(y) > 0.99) continue;
            double psi = 2.0 * Math.PI * tr.NextDouble(), ca = Math.Cos(psi), sa = Math.Sin(psi);   // a small step in any direction on the surface
            double e = 1e-4, x2 = x + e * (ca * tx + sa * bx), y2 = y + e * (ca * ty + sa * by), z2 = z + e * (ca * tz + sa * bz), l2 = Math.Sqrt(x2 * x2 + y2 * y2 + z2 * z2);
            x2 /= l2; y2 /= l2; z2 /= l2;
            double ux, uy, uz, wx, wy, wz;
            AM.ShadingFrame(x2, y2, z2, x2, y2, z2, 0, 1, 0, 0, 1, 0, out ux, out uy, out uz, out wx, out wy, out wz);
            double ang = Math.Acos(Math.Max(-1.0, Math.Min(1.0, tx * ux + ty * uy + tz * uz)));
            worstJump = Math.Max(worstJump, ang / e * Math.Sqrt(Math.Max(1.0 - y * y, 1e-12)));   // turning rate x distance to the axis
        }
        Check("I5 grain direction: unit length, on the surface, along the circles of latitude, and continuous (no jumps) away from the poles",
              worstOrtho < 1e-9 && worstJump < 1.5, string.Format("largest error {0:E1}; largest turning rate x distance to the axis {1:F3} (a smooth field: about 1 at most); {2} of 20000 points exactly on the axis", worstOrtho, worstJump, poles));
    }

    // E1 at view v by quadrature over the microfacet slopes: u = r^2 / (1 + r^2) and the azimuth on an even grid (that grid
    // follows the GGX distribution of projected area exactly), weight G2 |v.h| / (v.z cos(theta_h)). Independent of the sampler.
    private static double SlopeQuadratureE1(double vx, double vy, double vz, double ax, double ay, int n)
    {
        double lv = AM.Lambda(vx, vy, vz, ax, ay), sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            double u = (i + 0.5) / n, r = Math.Sqrt(u / (1.0 - u));
            for (int j = 0; j < n; j++)
            {
                double ph = 2.0 * Math.PI * (j + 0.5) / n;
                double mx = ax * r * Math.Cos(ph), my = ay * r * Math.Sin(ph);
                double hl = Math.Sqrt(mx * mx + my * my + 1.0), hx = -mx / hl, hy = -my / hl, hz = 1.0 / hl;
                double voh = vx * hx + vy * hy + vz * hz;
                if (voh <= 0.0) continue;
                double lx = 2.0 * voh * hx - vx, ly = 2.0 * voh * hy - vy, lz = 2.0 * voh * hz - vz;
                if (lz <= 0.0) continue;
                double g2 = 1.0 / (1.0 + lv + AM.Lambda(lx, ly, lz, ax, ay));
                sum += g2 * voh / (vz * hz);
            }
        }
        return sum / ((double)n * n);
    }

    // Brushed metal under the sky: the light integral at one surface point (C# twin), n x n visible-normal samples plus n x n
    // cosine samples, balance heuristic. Grain: circles around the vertical axis through the sphere's center, turned by grainAngle.
    private static Vector3 AnisoSkyTwin(AT at, double[] n, double[] k, double[] msc, Vector3 d, Vector3 nrm, double grainAngle, int G)
    {
        double tx, ty, tz, bx, by, bz;
        AM.ShadingFrame(nrm.x, nrm.y, nrm.z, nrm.x, nrm.y, nrm.z, 0, 1, 0, 0, Math.Cos(grainAngle), Math.Sin(grainAngle), out tx, out ty, out tz, out bx, out by, out bz);
        double vx = -(d.x * tx + d.y * ty + d.z * tz), vy = -(d.x * bx + d.y * by + d.z * bz), vz = -(d.x * nrm.x + d.y * nrm.y + d.z * nrm.z);
        if (vz <= 0.0) return Vector3.zero;
        double lv = AM.Lambda(vx, vy, vz, at.AlphaX, at.AlphaY);
        var f = new double[3];
        var sum = new double[3];
        for (int i = 0; i < G; i++)
            for (int j = 0; j < G; j++)
                for (int t = 0; t < 2; t++)
                {
                    double u1 = (i + 0.5) / G, u2 = (j + 0.5) / G, lx, ly, lz;
                    if (t == 0)
                    {
                        double hx, hy, hz;
                        AM.SampleVndf(vx, vy, vz, at.AlphaX, at.AlphaY, u1, u2, out hx, out hy, out hz);
                        double voh = vx * hx + vy * hy + vz * hz;
                        lx = 2.0 * voh * hx - vx; ly = 2.0 * voh * hy - vy; lz = 2.0 * voh * hz - vz;
                    }
                    else CosineDir(u1, u2, out lx, out ly, out lz);
                    if (lz <= 0.0) continue;
                    double hx2 = vx + lx, hy2 = vy + ly, hz2 = vz + lz, hl = Math.Sqrt(hx2 * hx2 + hy2 * hy2 + hz2 * hz2);
                    hx2 /= hl; hy2 /= hl; hz2 /= hl;
                    double pv = AM.D(hx2, hy2, hz2, at.AlphaX, at.AlphaY) / ((1.0 + lv) * 4.0 * vz), pc = lz / Math.PI;
                    at.EvalConductor(n, k, msc, vx, vy, vz, lx, ly, lz, false, f);
                    float wx = (float)(lx * tx + ly * bx + lz * nrm.x), wy = (float)(lx * ty + ly * by + lz * nrm.y), wz = (float)(lx * tz + ly * bz + lz * nrm.z);
                    Vector3 L = GradSky(new Vector3(wx, wy, wz));
                    double w = lz / (pv + pc);
                    for (int c = 0; c < 3; c++) sum[c] += f[c] * w * L[c];
                }
        double norm = 1.0 / (G * G);
        return new Vector3((float)(sum[0] * norm), (float)(sum[1] * norm), (float)(sum[2] * norm));
    }

    // ------------------------------------------------------------------ J. sheen
    private static void SectionJ(MD ground)
    {
        var made = new List<UnityEngine.Object>();
        try { SectionJChecks(ground, made); }
        finally { foreach (UnityEngine.Object o in made) if (o != null) UnityEngine.Object.DestroyImmediate(o); }
    }

    private static void SectionJChecks(MD ground, List<UnityEngine.Object> made)
    {
        // J0 weight 0 switches the fibers off: the GPU receives exactly the base's data
        MD plain = MakeDielectric(new Color(0.5f, 0.05f, 0.05f, 1.0f), 0.5f, 1.5f, 0.0f);
        MD zero = MakeDielectric(new Color(0.5f, 0.05f, 0.05f, 1.0f), 0.5f, 1.5f, 0.0f);
        made.Add(plain);
        made.Add(zero);
        zero.SetSheen(true, 0.0f, Color.white, 0.4f);
        bool same0 = SameGpuData(plain, zero);
        Check("J0 sheen weight 0 sends the GPU exactly the base's record and tables", zero.CapabilityFlags == 0 && same0,
              string.Format("flags {0}, identical {1}", zero.CapabilityFlags, same0 ? "yes" : "no"));

        // J1 reciprocity of the fibers-over-base BRDF (C# twin)
        MD jr = MakeDielectric(new Color(0.5f, 0.05f, 0.05f, 1.0f), 0.4f, 1.5f, 0.3f);
        made.Add(jr);
        jr.SetSheen(true, 0.8f, new Color(0.9f, 0.7f, 0.8f, 1.0f), 0.4f);
        {
            SL sm = jr.SheenLayer;
            var rr = new System.Random(12);
            var f1 = new double[3];
            var f2 = new double[3];
            double worst = 0.0;
            for (int i = 0; i < 20000; i++)
            {
                double vx, vy, vz, lx, ly, lz;
                RandomDir(rr, out vx, out vy, out vz);
                RandomDir(rr, out lx, out ly, out lz);
                sm.Eval(vx, vy, vz, lx, ly, lz, false, f1);
                sm.Eval(lx, ly, lz, vx, vy, vz, false, f2);
                for (int c = 0; c < 3; c++) worst = Math.Max(worst, Math.Abs(f1[c] - f2[c]) / Math.Max(Math.Abs(f1[c]), 1e-12));
            }
            Check("J1 fibers over a base: the BRDF is reciprocal (light and view swapped)", worst < 1e-9, string.Format("largest relative difference {0:E1} over 20000 direction pairs", worst));
        }

        // J3 the fiber distribution is normalized (integral of D cos = 1) and the lobe sampler's pdf matches what it draws
        double worstNorm = 0.0, worstPdf = 0.0;
        var srng = new System.Random(3);
        foreach (double r in new[] { 0.07, 0.3, 1.0 })
        {
            double a = SM.Alpha(r), s = 0.0;
            const int n = 400000;
            for (int i = 0; i < n; i++) { double ct = (i + 0.5) / n; s += SM.D(ct, a) * ct; }
            worstNorm = Math.Max(worstNorm, Math.Abs(s * 2.0 * Math.PI / n - 1.0));
            foreach (double mu in new[] { 1.0, 0.5, 0.1 })
            {
                double vx = Math.Sqrt(1.0 - mu * mu), integral = 0.0;
                const int G = 600;
                for (int i = 0; i < G; i++)
                    for (int j = 0; j < G; j++)
                    {
                        double lz = (i + 0.5) / G, sl = Math.Sqrt(1.0 - lz * lz), ph = 2.0 * Math.PI * (j + 0.5) / G;
                        integral += SM.LobePdf(vx, 0.0, mu, sl * Math.Cos(ph), sl * Math.Sin(ph), lz, a);
                    }
                integral *= 2.0 * Math.PI / (G * G);
                int valid = 0;
                const int N = 400000;
                for (int i = 0; i < N; i++)
                {
                    double lx, ly, lz;
                    if (SM.LobeSample(vx, 0.0, mu, a, srng.NextDouble(), srng.NextDouble(), srng.NextDouble(), out lx, out ly, out lz)) valid++;
                }
                worstPdf = Math.Max(worstPdf, Math.Abs(integral - (double)valid / N));
            }
        }
        Check("J3 fiber distribution normalized (integral of D cos = 1) and the lobe pdf integrates to the share of valid samples it draws",
              worstNorm < 1e-6 && worstPdf < 4e-3, string.Format("normalization error {0:E1}; largest pdf mismatch {1:F5} (400000 samples)", worstNorm, worstPdf));

        // J4 the fibers' albedo table (what the GPU reads) against a fine quadrature of the scaled lobe
        {
            SL sm = jr.SheenLayer;
            MD low = MakeDielectric(new Color(0.5f, 0.05f, 0.05f, 1.0f), 0.4f, 1.5f, 0.0f);
            made.Add(low);
            low.SetSheen(true, 1.0f, Color.white, 0.07f);
            double worst = 0.0;
            var sb = new StringBuilder();
            foreach (SL m in new[] { sm, low.SheenLayer })
                foreach (int k in new[] { 31, 20, 10, 5, 2, 1 })
                {
                    double mu = SL.MuSq(k), fine = SheenAlbedoFine(m, mu, 1024, 512);
                    worst = Math.Max(worst, Math.Abs(m.Albedo[k] - fine));
                    if (k == 2 || k == 10) sb.AppendFormat("alpha {0:F4} at {1:F1} deg: table {2:F4}, fine {3:F4}; ", m.Alpha, Math.Acos(mu) * 180.0 / Math.PI, m.Albedo[k], fine);
                }
            Check("J4 fibers' albedo table (128 bins x 4 x 48 azimuths) vs a fine quadrature (1024 x 512), roughness 0.4 and 0.07",
                  worst < 2e-3, sb + string.Format("largest difference {0:F5}", worst));
        }

        // J5 the sheen model against an exact layered reference: a random walk between the fibers and the base (C#)
        MD j5a = MakeDielectric(new Color(0.8f, 0.8f, 0.8f, 1.0f), 0.5f, 1.5f, 0.0f);
        MD j5b = MakeDielectric(new Color(0.5f, 0.03f, 0.03f, 1.0f), 0.4f, 1.5f, 0.3f);
        MC j5c = MakeConductor(GoldN, GoldK, 0.3f);
        made.Add(j5a); made.Add(j5b); made.Add(j5c);
        j5a.SetSheen(true, 1.0f, new Color(0.9f, 0.9f, 0.9f, 1.0f), 0.4f);
        j5b.SetSheen(true, 1.0f, new Color(0.8f, 0.6f, 0.7f, 1.0f), 0.3f);
        j5c.SetSheen(true, 0.7f, new Color(0.9f, 0.9f, 0.9f, 1.0f), 0.6f);
        var lrng = new System.Random(55);
        double worst5 = 0.0;
        var sb5 = new StringBuilder();
        foreach (var hc in new[] { new KeyValuePair<string, MB>("gray base", j5a), new KeyValuePair<string, MB>("red base, pink fibers", j5b), new KeyValuePair<string, MB>("gold, fibers 0.7", j5c) })
        {
            SL sm = hc.Value.SheenLayer;
            double[] fineTable = SheenAlbedoTableFine(sm, 128);
            double worstCase = 0.0;
            sb5.Append(hc.Key + ":");
            foreach (double deg in new[] { 0.0, 45.0, 70.0, 85.0 })
            {
                double mu = Math.Cos(deg * Math.PI / 180.0);
                double[] model = SheenModelAlbedo(sm, mu, false, 48);
                double[] exact = LayeredSheenReference(sm, mu, fineTable, 40000, lrng);
                for (int c = 0; c < 3; c++) worstCase = Math.Max(worstCase, Math.Abs(model[c] - exact[c]));
                sb5.AppendFormat(" {0:F0} deg {1:F3}/{2:F3}", deg, Lum(model), Lum(exact));
            }
            worst5 = Math.Max(worst5, worstCase);
            sb5.AppendFormat(" (largest {0:F4}); ", worstCase);
        }
        Check("J5 sheen model vs an exact layered reference (C# random walk between fibers and base), reflectance by angle (model/exact, luminance)",
              worst5 < 0.01, sb5 + string.Format("largest difference over every color and angle {0:F4}", worst5));

        // J2 GPU white furnace: fibers over a white base keep all the light
        var cases = new List<KeyValuePair<string, MB>>();
        foreach (float r in new[] { 0.3f, 0.07f })
        {
            MD d = MakeDielectric(new Color(0.8f, 0.8f, 0.8f, 1.0f), 0.5f, 1.5f, 0.0f);
            made.Add(d);
            d.SetSheen(true, 1.0f, new Color(0.7f, 0.5f, 0.9f, 1.0f), r);
            cases.Add(new KeyValuePair<string, MB>("fibers (roughness " + r.ToString("F2") + ") over a white dielectric", d));
        }
        MC m2 = MakeConductor(GoldN, GoldK, 0.3f);
        made.Add(m2);
        m2.SetSheen(true, 0.8f, Color.white, 0.6f);
        cases.Add(new KeyValuePair<string, MB>("fibers (roughness 0.60, weight 0.8) over a white metal (F = 1)", m2));
        foreach (var fc in cases)
        {
            using (var rig = SphereRig(fc.Value, ground, so => { Furnace(so, true); Samples(so, 32, 1); }))
            {
                rig.Frames(32);
                Stats s = Compare(rig, rig.Read(), 4, (mu, nrm) => Vec(1.0), 1, 0.0);
                Check("J2 white furnace, " + fc.Key + ": keeps all the light", s.N > 1000 && Math.Abs(s.Bias) < Math.Max(2e-3, 4.0 * s.SE),
                      string.Format("{0} pixels at 1024 samples: GPU mean {1:F5}, expected 1, difference {2:+0.00000;-0.00000} (noise {3:F5})", s.N, s.MeanGpu, s.Bias, s.SE));
            }
        }

        // J2b woven fabric (fibers over a grain): the sheen's energy tables use the base without its grain; the size of that error
        {
            MD weave = MakeDielectric(new Color(0.8f, 0.8f, 0.8f, 1.0f), 0.6f, 1.5f, 0.5f);
            made.Add(weave);
            weave.SetSheen(true, 0.8f, Color.white, 0.55f);
            weave.SetAnisotropy(true, 0.6f, MB.GrainMode.CirclesAroundAxis, Vector3.up, 0.0f);
            using (var rig = SphereRig(weave, ground, so => { Furnace(so, true); Samples(so, 32, 1); }))
            {
                rig.Frames(32);
                Stats s = Compare(rig, rig.Read(), 4, (mu, nrm) => Vec(1.0), 1, 0.0);
                Info("J2b white furnace, woven fabric (fibers over a grained white base): the fiber tables ignore the grain, an approximation",
                     string.Format("{0} pixels at 1024 samples: GPU mean {1:F5}, difference {2:+0.00000;-0.00000} (noise {3:F5}), per-pixel spread {4:F4}", s.N, s.MeanGpu, s.Bias, s.SE, s.Rms));
            }
        }

        // J6 GPU vs the C# twin in a furnace with real colors: velvet-like fibers over a red base
        MD j6 = MakeDielectric(new Color(0.3f, 0.02f, 0.08f, 1.0f), 0.7f, 1.5f, 0.5f);
        made.Add(j6);
        j6.SetSheen(true, 1.0f, new Color(0.8f, 0.5f, 0.6f, 1.0f), 0.3f);
        {
            SL sm = j6.SheenLayer;
            const int T = 128;
            var table = new Vector3[T + 1];
            for (int k = 0; k <= T; k++)
            {
                double[] r = SheenModelAlbedo(sm, Math.Max(k / (double)T, 1e-3), false, 48);
                table[k] = new Vector3((float)r[0], (float)r[1], (float)r[2]);
            }
            using (var rig = SphereRig(j6, ground, so => { Furnace(so, false); Samples(so, 32, 1); }))
            {
                rig.Frames(32);
                Stats s = Compare(rig, rig.Read(), 4, (mu, nrm) =>
                {
                    double x = Math.Max(0.0, Math.Min(1.0, mu)) * T;
                    int i = Math.Min((int)x, T - 1);
                    return Vector3.Lerp(table[i], table[i + 1], (float)(x - i));
                }, 3, 0.0);
                Check("J6 velvet-like fibers (roughness 0.3) over a red base: GPU vs the C# twin in a furnace, every color", s.N > 1000 && Math.Abs(s.Bias) < Math.Max(2e-3, 4.0 * s.SE),
                      StatLine(s, "twin") + " at 1024 samples");
            }
        }

        // J7 a fiber-covered ground lit by the lamp: light sampling + fiber-or-base sampling + MIS vs the C# light integral
        MD j7 = MakeDielectric(new Color(0.5f, 0.03f, 0.03f, 1.0f), 0.6f, 1.5f, 0.0f);
        made.Add(j7);
        j7.SetSheen(true, 1.0f, new Color(0.8f, 0.8f, 0.9f, 1.0f), 0.35f);
        SL sm7 = j7.SheenLayer;
        GroundCheck("J7 fiber-covered ground (red base, fibers of roughness 0.35) lit by the lamp: GPU vs the C# light integral",
                    j7, (vx, vy, vz, lx, ly, lz, f) => sm7.Eval(vx, vy, vz, lx, ly, lz, false, f), true, new Glow[0]);
    }

    // Albedo of the scaled white fiber lobe toward cosine mu: integral of S N(mu) N(l) cos over the hemisphere, n x m grid
    private static double SheenAlbedoFine(SL sm, double mu, int n, int m)
    {
        mu = Math.Max(mu, MM.MinMu);
        double vx = Math.Sqrt(1.0 - mu * mu), sum = 0.0, nv = sm.ScaleAt(mu);
        for (int i = 0; i < n; i++)
        {
            double lz = (i + 0.5) / n, sl = Math.Sqrt(1.0 - lz * lz), nl = sm.ScaleAt(lz), row = 0.0;
            for (int j = 0; j < m; j++)
            {
                double ph = Math.PI * (j + 0.5) / m;
                row += SM.Brdf(vx, 0.0, mu, sl * Math.Cos(ph), sl * Math.Sin(ph), lz, sm.Alpha);
            }
            sum += row * nl * lz;
        }
        return nv * sum * 2.0 * Math.PI / ((double)n * m);
    }

    private static double[] SheenAlbedoTableFine(SL sm, int points)
    {
        var t = new double[points + 1];
        for (int k = 0; k <= points; k++) t[k] = SheenAlbedoFine(sm, Math.Max(k / (double)points, MM.MinMu), 256, 128);
        return t;
    }

    // Directional albedo of the sheen model (C# twin) toward cosine mu, per color: G x G samples of three techniques (the base's
    // visible normals, cosine, uniform hemisphere), balance heuristic
    private static double[] SheenModelAlbedo(SL sm, double mu, bool white, int G)
    {
        double vx = Math.Sqrt(Math.Max(1.0 - mu * mu, 0.0)), vy = 0.0, vz = mu;
        double aB = MM.Alpha(sm.Base.Roughness);
        var f = new double[3];
        var sum = new double[3];
        for (int i = 0; i < G; i++)
            for (int j = 0; j < G; j++)
            {
                double u1 = (i + 0.5) / G, u2 = (j + 0.5) / G;
                for (int t = 0; t < 3; t++)
                {
                    double lx, ly, lz;
                    if (t == 0) SampleVndfReflect(vx, vy, vz, aB, u1, u2, out lx, out ly, out lz);
                    else if (t == 1) CosineDir(u1, u2, out lx, out ly, out lz);
                    else { lz = u1; double r = Math.Sqrt(Math.Max(1.0 - lz * lz, 0.0)); lx = r * Math.Cos(2.0 * Math.PI * u2); ly = r * Math.Sin(2.0 * Math.PI * u2); }
                    if (lz <= 0.0) continue;
                    double pdfSum = VndfPdf(vx, vy, vz, lx, ly, lz, aB) + lz / Math.PI + 1.0 / (2.0 * Math.PI);
                    sm.Eval(vx, vy, vz, lx, ly, lz, white, f);
                    for (int c = 0; c < 3; c++) sum[c] += f[c] * lz / pdfSum;
                }
            }
        for (int c = 0; c < 3; c++) sum[c] /= G * G;
        return sum;
    }

    // Exact layered reference for fibers over a base (light arriving at cosine mu, per color), by a random walk, independent of
    // the model's energy tables: the fibers reflect w c x their albedo (fine quadrature) at once and let 1 - w x albedo through
    // unscattered; the base reflects lobe by lobe (its own model, SampleWalk); light going up leaves through the fibers
    // (1 - w x albedo at its angle) or is reflected back down by them (a direction drawn uniformly, weight w c S N N cos / pdf).
    private static double[] LayeredSheenReference(SL sm, double mu, double[] fine, int paths, System.Random rng)
    {
        Func<double, double> albedo = m =>
        {
            double x = Math.Max(0.0, Math.Min(1.0, m)) * (fine.Length - 1);
            int i = Math.Min((int)x, fine.Length - 2);
            double fr = x - i;
            return fine[i] * (1.0 - fr) + fine[i + 1] * fr;
        };
        double esV = albedo(mu);
        var acc = new double[3];
        var ws = new double[3];
        var w = new double[3];
        for (int p = 0; p < paths; p++)
        {
            double vx = Math.Sqrt(Math.Max(1.0 - mu * mu, 0.0)), vy = 0.0, vz = mu;
            for (int c = 0; c < 3; c++) w[c] = 1.0 - sm.Weight * esV;
            for (int b = 0; b < 400; b++)
            {
                double lx, ly, lz;
                if (!sm.Base.SampleWalk(vx, vy, vz, rng.NextDouble(), rng.NextDouble(), rng.NextDouble(), out lx, out ly, out lz, ws) || lz <= 1e-9) break;
                double t = 1.0 - sm.Weight * albedo(lz);
                double oz = rng.NextDouble(), orr = Math.Sqrt(Math.Max(1.0 - oz * oz, 0.0)), oph = 2.0 * Math.PI * rng.NextDouble();
                double ox = orr * Math.Cos(oph), oy = orr * Math.Sin(oph);
                // seen from below the fibers look the same: the up-going light comes from (-lx, -ly, lz) in the mirrored frame
                double fl = oz > 0.0 ? SM.Brdf(-lx, -ly, lz, ox, oy, oz, sm.Alpha) * sm.ScaleAt(lz) * sm.ScaleAt(oz) * oz * 2.0 * Math.PI : 0.0;
                double left = 0.0;
                for (int c = 0; c < 3; c++)
                {
                    w[c] *= ws[c];
                    acc[c] += w[c] * t;
                    w[c] *= sm.Weight * sm.Color[c] * fl;
                    left = Math.Max(left, w[c]);
                }
                if (left < 1e-7) break;
                vx = -ox; vy = -oy; vz = oz;   // goes down again: arrives at the base from this direction
            }
        }
        var r = new double[3];
        for (int c = 0; c < 3; c++) r[c] = sm.Weight * sm.Color[c] * esV + acc[c] / paths;
        return r;
    }

    // ------------------------------------------------------------------ K. thin film
    private static void SectionK(MD ground)
    {
        var made = new List<UnityEngine.Object>();
        try { SectionKChecks(ground, made); }
        finally { foreach (UnityEngine.Object o in made) if (o != null) UnityEngine.Object.DestroyImmediate(o); }
    }

    private static void SectionKChecks(MD ground, List<UnityEngine.Object> made)
    {
        var rgb = new double[3];
        var refc = new double[3];

        // K0 a film of thickness 0 is no film: the substrate's own Fresnel reflectance, for any film index
        double worst0 = 0.0;
        foreach (double nf in new[] { 1.33, 1.47, 2.0 })
            foreach (double ns in new[] { 1.0, 1.333, 1.5 })
                for (int i = 0; i <= 200; i++)
                {
                    double mu = Math.Max(i / 200.0, 1e-3);
                    TF.Reflectance(mu, nf, ns, 0.0, rgb);
                    double F = MM.FresnelExact(mu, ns);
                    for (int c = 0; c < 3; c++) worst0 = Math.Max(worst0, Math.Abs(rgb[c] - F));
                }
        Check("K0 a film of thickness 0 reflects exactly what the bare substrate does (Fresnel), every color, film index 1.33 to 2", worst0 < 1e-9,
              string.Format("largest difference {0:E1}", worst0));

        // K1 thick films (10 to 200 micrometres, far beyond the 2000 nm range) tend to the incoherent sum of their reflections:
        // their interference stripes are much finer than a color band, and each 5 nm band is averaged exactly.
        double worst1 = 0.0;
        var sb1 = new StringBuilder();
        foreach (double d in new[] { 10000.0, 50000.0, 200000.0 })
        {
            double w = 0.0;
            for (int i = 1; i <= 20; i++)
            {
                double mu = i / 20.0;
                TF.Reflectance(mu, 1.47, 1.333, d, rgb);
                double inc = 0.5 * (Incoherent(mu, 1.47, 1.333, false) + Incoherent(mu, 1.47, 1.333, true));
                for (int c = 0; c < 3; c++) w = Math.Max(w, Math.Abs(rgb[c] - inc));
            }
            worst1 = Math.Max(worst1, w);
            sb1.AppendFormat("{0:F0} micrometres: {1:F5}; ", d / 1000.0, w);
        }
        Check("K1 thick oil films on water (10 to 200 micrometres) give the incoherent sum of their reflections in every color (interference averaged out)", worst1 < 1e-3,
              sb1 + "largest difference " + worst1.ToString("F5"));

        // K2 the 72 exact band averages (5 nm) against the same color weights integrated every 0.25 nm
        double worst2 = 0.0, worst2thin = 0.0;
        string where2 = "";
        for (int d = 0; d <= 2000; d += 20)
            for (int i = 1; i <= 10; i++)
            {
                double mu = i / 10.0;
                foreach (double[] pair in new[] { new[] { 1.333, 1.0 }, new[] { 1.47, 1.333 } })
                {
                    TF.Reflectance(mu, pair[0], pair[1], d, rgb);
                    TF.ReferenceReflectance(mu, pair[0], pair[1], d, 0.25, refc);
                    for (int c = 0; c < 3; c++)
                    {
                        double e = Math.Abs(rgb[c] - Math.Max(0.0, Math.Min(1.0, refc[c])));
                        if (e > worst2) { worst2 = e; where2 = string.Format("{0} nm at {1:F0} deg", d, Math.Acos(mu) * 180.0 / Math.PI); }
                        if (d <= 1000) worst2thin = Math.Max(worst2thin, e);
                    }
                }
            }
        Check("K2 film color: the 72 bands of 5 nm (each averaged exactly) vs the same spectrum integrated every 0.25 nm, soap film and oil on water, 0 to 2000 nm",
              worst2 < 3e-3, string.Format("largest difference {0:F5} ({1}); up to 1000 nm {2:F5}", worst2, where2, worst2thin));

        // K3 energy: a clear film reflects + transmits 100 % at every wavelength and angle, for s and p (independent transmission formula)
        double worst3 = 0.0;
        for (int i = 0; i <= 100; i++)
        {
            double mu = Math.Max(i / 100.0, 1e-3);
            foreach (double d in new[] { 37.0, 250.0, 1300.0 })
                foreach (double il in new[] { 1.0 / 400.0, 1.0 / 550.0, 1.0 / 700.0 })
                    foreach (double[] pair in new[] { new[] { 1.333, 1.0 }, new[] { 1.47, 1.333 }, new[] { 2.2, 1.5 } })
                    {
                        double R = TF.Airy(mu, pair[0], pair[1], d, il);
                        double T = 0.5 * (TF.AiryT(mu, pair[0], pair[1], d, il, false) + TF.AiryT(mu, pair[0], pair[1], d, il, true));
                        worst3 = Math.Max(worst3, Math.Abs(R + T - 1.0));
                    }
        }
        Check("K3 a clear film reflects + transmits 100 % (Airy reflection vs the independent Airy transmission sum, s and p, 3 films, 3 wavelengths)",
              worst3 < 1e-12, string.Format("largest error {0:E1}", worst3));

        // K8 the table the GPU reads (angle x optical thickness) against the exact reflectance at random points, for the oil
        // slick (oil on water, to 1500 nm) and a soap bubble (to 1800 nm), at angles up to 72 deg; the mean over all angles too
        {
            var trng = new System.Random(8);
            double worst8 = 0.0, mean8 = 0.0;
            int count = 0;
            var sb8 = new StringBuilder();
            foreach (double[] cfg in new[] { new[] { 1.47, 1.333, 1500.0 }, new[] { 1.333, 1.0, 1800.0 } })
            {
                float[] table = TF.Table(cfg[0], cfg[1], cfg[2]);
                double w = 0.0;
                var a = new double[3];
                var b = new double[3];
                for (int i = 0; i < 4000; i++)
                {
                    double mu = trng.NextDouble(), d = trng.NextDouble() * cfg[2];
                    TF.Reflectance(mu, cfg[0], cfg[1], d, a);
                    TF.Lookup(table, mu, cfg[0], d, cfg[2], b);
                    for (int c = 0; c < 3; c++)
                    {
                        double e = Math.Abs(a[c] - b[c]);
                        mean8 += e;
                        count++;
                        if (mu > 0.3) w = Math.Max(w, e);
                    }
                }
                worst8 = Math.Max(worst8, w);
                sb8.AppendFormat("film {0} on {1}: {2} thickness rows, largest {3:F5}; ", cfg[0], cfg[1], table.Length / (TF.TableCos * 3), w);
            }
            mean8 /= Math.Max(count, 1);
            Check("K8 the film table the GPU reads vs the exact reflectance (4000 random angles and thicknesses each), angles up to 72 deg", worst8 < 3e-3,
                  sb8 + string.Format("mean difference over all angles {0:F6}", mean8));
        }

        // K5 quarter wave: an anti-reflection film (index sqrt(1.5) on glass 1.5, thickness 550 / (4 n) nm) reflects nothing at 550 nm straight on
        double nAR = Math.Sqrt(1.5), dAR = 550.0 / (4.0 * nAR);
        double r550 = TF.Airy(1.0, nAR, 1.5, dAR, 1.0 / 550.0);
        TF.Reflectance(1.0, nAR, 1.5, dAR, rgb);
        Check("K5 quarter-wave anti-reflection film: no reflection at 550 nm straight on, green suppressed most",
              r550 < 1e-12 && rgb[1] < rgb[0] && rgb[1] < rgb[2] && rgb[1] < 0.3 * MM.FresnelExact(1.0, 1.5),
              string.Format("reflectance at 550 nm {0:E1}; R {1:F4} G {2:F4} B {3:F4} (bare glass {4:F4})", r550, rgb[0], rgb[1], rgb[2], MM.FresnelExact(1.0, 1.5)));

        // K7 GPU film reflectance per color at the view angle (data view) vs the C# twin, oil slick preset (thickness varies over the sphere)
        MD oil = Find<MD>("Dielectric_OilSlick");
        if (oil != null)
        {
            double nf = Mathf.Max(oil.ThinFilm.ior, 1.0f), ns = oil.Ior;
            float top = oil.ThinFilm.thicknessTopNM, bottom = oil.ThinFilm.thicknessBottomNM, swirl = oil.ThinFilm.swirl;
            uint seed = oil.FilmSeed;
            using (var rig = SphereRig(oil, ground, so => { Mode(so, 3); Samples(so, 16, 1); }))
            {
                rig.Frames(64);
                var r = new double[3];
                Stats s = CompareSphere(rig, rig.Read(), 4, (o, d, nrm, mu) =>
                {
                    double th = TF.Thickness(top, bottom, swirl, seed, nrm.x * SphereRadius, nrm.y * SphereRadius, nrm.z * SphereRadius);
                    TF.Reflectance(mu, nf, ns, th, r);
                    return new Vector3((float)r[0], (float)r[1], (float)r[2]);
                }, 3, 0.4);
                Check("K7 GPU film reflectance per color at the view angle vs C#, oil slick preset (thickness 300 to 500 nm with swirls)",
                      s.N > 1000 && s.MaxAbs < 3e-3, string.Format("{0} pixels x 3 colors, largest error {1:F6}, mean {2:F7}", s.N, s.MaxAbs, s.MeanAbs));
            }
        }
        else Check("K7 GPU film reflectance vs C#", false, "Dielectric_OilSlick.asset not found");

        // K4 thin shell (soap bubble): a white furnace keeps all the light; under a sky that changes with direction, GPU vs C# twin
        MT bubble = MakeTransmissive(1.333f, Color.white);
        made.Add(bubble);
        bubble.SetThinFilm(true, 300.0f, 700.0f, 1.333f, 0.3f, 3, true);
        using (var rig = SphereRig(bubble, ground, so => { Furnace(so, true); Samples(so, 32, GlassBounces); }))
        {
            rig.Frames(32);
            Stats s = Compare(rig, rig.Read(), 4, (mu, nrm) => Vec(1.0), 3, 0.0);
            Check("K4 white furnace, soap bubble (film 300 to 700 nm with swirls): reflected + passed straight through keeps all the light, every color",
                  s.N > 1000 && Math.Abs(s.Bias) < Math.Max(1e-3, 4.0 * s.SE), StatLine(s, "expected") + " at 1024 samples");
        }
        using (var rig = SphereRig(bubble, ground, so => { GradientSky(so, GradZen, GradHor, GradBelow); Samples(so, 32, GlassBounces); }))
        {
            rig.Frames(32);
            Stats s = CompareSphere(rig, rig.Read(), 4, (o, d, nrm, mu) => ExpectShell(o, d, 1.333, 300.0, 700.0, 0.3, 3u, 0, GlassBounces, 1.0), 3, 0.0);
            Check("K4b soap bubble under a sky that changes with direction: GPU vs C# twin (film reflection per color, light through the shell)",
                  s.N > 1000 && Math.Abs(s.Bias) < Math.Max(0.003, 4.0 * s.SE), StatLine(s, "twin") + " at 1024 samples");
        }

        // K6 a film on a white dielectric in a white furnace: the body behind the film sends back what the film lets in
        foreach (float rough in new[] { 0.05f, 0.3f })
        {
            MD fd = MakeDielectric(new Color(0.8f, 0.8f, 0.8f, 1.0f), rough, 1.333f, 0.0f);
            made.Add(fd);
            fd.SetThinFilm(true, 400.0f, 400.0f, 1.47f, 0.0f, 1, false);
            using (var rig = SphereRig(fd, ground, so => { Furnace(so, true); Samples(so, 32, 1); }))
            {
                rig.Frames(32);
                Stats s = Compare(rig, rig.Read(), 4, (mu, nrm) => Vec(1.0), 3, 0.0);
                string line = string.Format("{0} pixels x 3 colors at 1024 samples: GPU mean {1:F5}, expected 1, difference {2:+0.00000;-0.00000} (noise {3:F5}), per-pixel spread {4:F4}",
                                            s.N, s.MeanGpu, s.Bias, s.SE, s.Rms);
                if (rough < 0.1f)
                    Check("K6 white furnace, oil film (400 nm) on a smooth white body (roughness 0.05): keeps all the light, every color",
                          s.N > 1000 && Math.Abs(s.Bias) < Math.Max(3e-3, 4.0 * s.SE), line);
                else Info("   same on a rough surface (roughness 0.3): the film's energy split at the surface's own angle is an approximation there", line);
            }
        }
    }

    // Incoherent sum of all reflections in a thick film (no interference), one polarization: r01^2 + T01^2 r12^2 / (1 - r01^2 r12^2)
    private static double Incoherent(double c0, double nf, double ns, bool p)
    {
        double s2 = 1.0 - c0 * c0, cf = Math.Sqrt(Math.Max(1.0 - s2 / (nf * nf), 0.0)), cs = Math.Sqrt(Math.Max(1.0 - s2 / (ns * ns), 0.0));
        double a = p ? (nf * c0 - cf) / (nf * c0 + cf) : (c0 - nf * cf) / (c0 + nf * cf);
        double b = p ? (ns * cf - nf * cs) / (ns * cf + nf * cs) : (nf * cf - ns * cs) / (nf * cf + ns * cs);
        double A = a * a, B = b * b;
        return A + (1.0 - A) * (1.0 - A) * B / (1.0 - A * B);
    }

    // Expected radiance of a camera ray through a thin shell (center SphereCenter, radius SphereRadius) under the gradient sky: at
    // every hit the film reflects R per color (thickness from the twin field) and the rest goes straight on; the average over
    // both choices, with the same bounce limit as the GPU. A sphere is convex, so the shell is followed exactly, in double
    // precision: light leaving it outward goes to the sky, light inside crosses the chord -2 (p - c).w to its next hit.
    private static Vector3 ExpectShell(Vector3 o, Vector3 d, double nf, double top, double bottom, double swirl, uint seed, int b, int maxB, double weight)
    {
        double ox = o.x - SphereCenter.x, oy = o.y - SphereCenter.y, oz = o.z - SphereCenter.z, dx = d.x, dy = d.y, dz = d.z;
        double dl = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        dx /= dl; dy /= dl; dz /= dl;
        double t;
        if (!TwinSphere(ox, oy, oz, dx, dy, dz, 0.0, 0.0, 0.0, SphereRadius, 1e30, out t)) return GradSky(d);
        var res = new double[3];
        ShellAt(ox + t * dx, oy + t * dy, oz + t * dz, dx, dy, dz, nf, top, bottom, swirl, seed, b, maxB, weight, res);
        return new Vector3((float)res[0], (float)res[1], (float)res[2]);
    }

    // Light arriving at the shell point p (from the center) along d: what goes back along -d, per color (res). b = index of the
    // trace that found this hit; at the bounce limit the GPU stops without scattering.
    private static void ShellAt(double px, double py, double pz, double dx, double dy, double dz, double nf, double top, double bottom, double swirl, uint seed,
                                int b, int maxB, double weight, double[] res)
    {
        res[0] = 0.0; res[1] = 0.0; res[2] = 0.0;
        if (b == maxB || weight < 1e-12) return;
        double R0 = SphereRadius, pl = Math.Sqrt(px * px + py * py + pz * pz);
        px *= R0 / pl; py *= R0 / pl; pz *= R0 / pl;   // exactly on the sphere
        double nx = px / R0, ny = py / R0, nz = pz / R0, dn = dx * nx + dy * ny + dz * nz;
        bool fromOutside = dn < 0.0;
        double th = TF.Thickness(top, bottom, swirl, seed, px, py, pz);
        var R = new double[3];
        TF.Reflectance(Math.Abs(dn), nf, 1.0, th, R);
        double rm = (R[0] + R[1] + R[2]) / 3.0;
        double rx = dx - 2.0 * dn * nx, ry = dy - 2.0 * dn * ny, rz = dz - 2.0 * dn * nz;   // mirrored about the surface
        var refl = new double[3];
        var thru = new double[3];
        if (fromOutside)
        {
            Vector3 s = GradSky(new Vector3((float)rx, (float)ry, (float)rz));   // reflected outward: the sky
            refl[0] = s.x; refl[1] = s.y; refl[2] = s.z;
            double ch = -2.0 * (px * dx + py * dy + pz * dz);                     // through: the chord to the far side
            ShellAt(px + ch * dx, py + ch * dy, pz + ch * dz, dx, dy, dz, nf, top, bottom, swirl, seed, b + 1, maxB, weight * (1.0 - rm), thru);
        }
        else
        {
            double ch = -2.0 * (px * rx + py * ry + pz * rz);                     // reflected back inside: the next chord
            ShellAt(px + ch * rx, py + ch * ry, pz + ch * rz, rx, ry, rz, nf, top, bottom, swirl, seed, b + 1, maxB, weight * rm, refl);
            Vector3 s = GradSky(new Vector3((float)dx, (float)dy, (float)dz));    // through, outward: the sky
            thru[0] = s.x; thru[1] = s.y; thru[2] = s.z;
        }
        for (int c = 0; c < 3; c++) res[c] = R[c] * refl[c] + (1.0 - R[c]) * thru[c];
    }

    // ------------------------------------------------------------------ L. subsurface
    private static void SectionL(MD ground)
    {
        var made = new List<UnityEngine.Object>();
        try { SectionLChecks(ground, made); }
        finally { foreach (UnityEngine.Object o in made) if (o != null) UnityEngine.Object.DestroyImmediate(o); }
    }

    private static void SectionLChecks(MD ground, List<UnityEngine.Object> made)
    {
        // L0 subsurface off: the GPU receives exactly the plain transmissive data
        MT plain = MakeTransmissive(1.4f, new Color(0.9f, 0.8f, 0.7f, 1.0f));
        MT off = MakeTransmissive(1.4f, new Color(0.9f, 0.8f, 0.7f, 1.0f));
        made.Add(plain);
        made.Add(off);
        off.SetSubsurface(false, new Color(0.5f, 0.4f, 0.3f, 1.0f), new Vector3(1.0f, 1.0f, 1.0f), 0.0f, 512);
        bool same0 = SameGpuData(plain, off);
        Check("L0 subsurface off sends the GPU exactly the plain transmissive record and tables", off.CapabilityFlags == 0 && same0,
              string.Format("flags {0}, identical {1}", off.CapabilityFlags, same0 ? "yes" : "no"));

        // L2 the color seen from far: a thick flat piece walked again (C#, with absorption, a fresh random sequence, no histogram)
        // reflects the color that was asked for, for the skin and marble presets
        bool ok2 = true;
        var sb2 = new StringBuilder();
        foreach (string name in new[] { "Transmissive_Skin", "Transmissive_Marble" })
        {
            MT m = Find<MT>(name);
            if (m == null) { ok2 = false; sb2.Append(name + " not found; "); continue; }
            Vector3 alb = m.SubsurfaceAlbedo;
            sb2.Append(name.Replace("Transmissive_", "") + ":");
            for (int c = 0; c < 3; c++)
            {
                const int paths = 200000;
                double want = m.Subsurface.color[c];
                double got = SS.DirectSlab(alb[c], m.IndexN, m.Subsurface.anisotropyG, paths, 900 + c);
                double sigma = Math.Sqrt(Math.Max(got * (1.0 - got), 1e-9) / paths);
                ok2 &= Math.Abs(got - want) < Math.Max(0.005, 4.0 * sigma);
                sb2.AppendFormat(" {0} {1:F4}/{2:F4}", "RGB"[c], want, got);
            }
            sb2.Append("; ");
        }
        Check("L2 subsurface color: a thick flat piece walked again (independent random walk with absorption) reflects the color asked for (asked/walked)",
              ok2, sb2 + "tolerance 0.005 or 4 x the walk's noise");

        // L1 white furnace: a subsurface body that absorbs nothing (color at its largest: albedo 1) keeps all the light
        MT white = MakeTransmissive(1.4f, Color.white);
        made.Add(white);
        white.SetSubsurface(true, Color.white, new Vector3(2.0f, 2.0f, 2.0f), 0.0f, 8192);
        using (var rig = SphereRig(white, ground, so => { Furnace(so, true); Samples(so, 32, 256); }))
        {
            rig.Frames(32);
            Stats s = Compare(rig, rig.Read(), 4, (mu, nrm) => Vec(1.0), 3, 0.0);
            Check("L1 white furnace, subsurface body absorbing nothing (mean free path 2 mm, index 1.4): keeps all the light, every color",
                  s.N > 1000 && Math.Abs(s.Bias) < Math.Max(2e-3, 4.0 * s.SE), StatLine(s, "expected") + string.Format(" at 1024 samples; albedo {0:F4}", white.SubsurfaceAlbedo.x));
        }

        // L3 skin-like body (Jensen 2001 skin2 coefficients, smooth surface) under a sky that changes with direction:
        // GPU vs an independent C# random walk of the same sphere (one color at a time, absorption by survival)
        MT skin = MakeTransmissive(1.4f, Color.white);
        made.Add(skin);
        skin.SetSubsurface(true, new Color(0.5508f, 0.3621f, 0.277f, 1.0f), new Vector3(0.9066f, 0.6024f, 0.5168f), 0.0f, 2048);
        {
            Vector3 sS = skin.SubsurfaceScatteringPerCm, sA = skin.SubsurfaceAbsorptionPerCm;
            var wrng = new System.Random(77);
            long cutCount = 0, pathCount = 0;
            using (var rig = SphereRig(skin, ground, so => { GradientSky(so, GradZen, GradHor, GradBelow); Samples(so, 32, 256); }))
            {
                rig.Frames(32);
                List<Vector3> gp, rp;
                Stats s = CompareSphereSubset(rig, rig.Read(), 2, 2, (o, d, nrm) =>
                {
                    var res = new Vector3();
                    for (int c = 0; c < 3; c++)
                    {
                        double sum = 0.0;
                        for (int k = 0; k < 12; k++)
                        {
                            bool cut;
                            sum += SubsurfaceWalkTwin(o, d, 1.4, sS[c], sA[c], 0.0, 2048, 256, c, wrng, out cut);
                            pathCount++; if (cut) cutCount++;
                        }
                        res[c] = (float)(sum / 12.0);
                    }
                    return res;
                }, 3, out gp, out rp);
                Check("L3 skin-like subsurface sphere (index 1.4, smooth) under a sky that changes with direction: GPU vs an independent C# random walk",
                      s.N > 300 && Math.Abs(s.Bias) < Math.Max(0.005, 4.0 * s.SE),
                      StatLine(s, "walk") + string.Format(" (48 walks per pixel and color); walks cut by the step budget {0:F3} %", 100.0 * cutCount / Math.Max(pathCount, 1)));
            }
        }

        // L4 the fast walk inside (own sphere, colors by one-sample MIS) equals the general volume path (full scene trace per step,
        // average-color distances) for the same coefficients: GPU vs GPU
        MT fast = MakeTransmissive(1.4f, Color.white);
        made.Add(fast);
        fast.SetSubsurface(true, new Color(0.5f, 0.45f, 0.4f, 1.0f), new Vector3(3.0f, 2.5f, 2.0f), 0.3f, 4096);
        Vector3 fs = fast.SubsurfaceScatteringPerCm, fa = fast.SubsurfaceAbsorptionPerCm;
        MT slow = MakeTransmissive(1.4f, new Color(Mathf.Exp(-fa.x), Mathf.Exp(-fa.y), Mathf.Exp(-fa.z), 1.0f));
        made.Add(slow);
        SetMT(slow, "scatteringPerCm", fs);
        SetMT(slow, "anisotropyG", 0.3f);
        {
            Vector4[] imgFast = RenderSphereImage(fast, ground), imgSlow = RenderSphereImage(slow, ground);
            bool ok = true;
            var sb4 = new StringBuilder();
            using (var probe = new Rig(SphereRes, SphereRes, SphereCam, Quaternion.identity, SphereFov))
            for (int c = 0; c < 3; c++)
            {
                double sf = 0.0, ss = 0.0, sd = 0.0, sd2 = 0.0;
                int n = 0;
                for (int y = 0; y < SphereRes; y++)
                    for (int x = 0; x < SphereRes; x++)
                    {
                        Vector3 o, d, nrm;
                        probe.Ray(x + 0.5f, y + 0.5f, out o, out d);
                        if (!HitSphere(o, d, SphereCenter, SphereRadius, out nrm) || Vector3.Dot(-d, nrm) < 0.2f) continue;
                        double a = Px(imgFast, SphereRes, SphereRes, x, y)[c], b = Px(imgSlow, SphereRes, SphereRes, x, y)[c];
                        sf += a; ss += b; sd += a - b; sd2 += (a - b) * (a - b);
                        n++;
                    }
                double mean = sd / Math.Max(n, 1), se = Math.Sqrt(sd2 / Math.Max(n, 1)) / Math.Sqrt(Math.Max(n, 1)), tol = Math.Max(1e-3, 4.0 * se);
                ok &= n > 1000 && Math.Abs(mean) < tol;
                sb4.AppendFormat("{0}: fast {1:F5}, general {2:F5}, difference {3:+0.00000;-0.00000} (noise {4:F5}); ", "RGB"[c], sf / Math.Max(n, 1), ss / Math.Max(n, 1), mean, se);
            }
            Check("L4 subsurface fast walk vs the general volume path for the same coefficients (scattering " + fs.x.ToString("F2") + " / " + fs.y.ToString("F2") + " / " + fs.z.ToString("F2") + " per cm, g 0.3): mean color over the sphere",
                  ok, sb4.ToString());
        }

        // L5 the step budget of the skin preset cuts almost no light path (C# walks entering the sphere at random); INFO for wax and marble
        foreach (string name in new[] { "Transmissive_Skin", "Transmissive_CandleWax", "Transmissive_Marble" })
        {
            MT m = Find<MT>(name);
            if (m == null) continue;
            Vector3 sS = m.SubsurfaceScatteringPerCm, sA = m.SubsurfaceAbsorptionPerCm;
            var crng = new System.Random(5);
            long cut = 0, total = 0, steps = 0;
            for (int i = 0; i < 6000; i++)
            {
                // a ray from far away at a random point of the sphere's disk, then one color
                double ux = 2.0 * crng.NextDouble() - 1.0, uy = 2.0 * crng.NextDouble() - 1.0;
                if (ux * ux + uy * uy >= 1.0) continue;
                var o = new Vector3((float)ux, (float)uy, -4.0f);
                bool wasCut;
                int c = i % 3, st;
                SubsurfaceWalkTwin(o, Vector3.forward, m.IndexN, sS[c], sA[c], m.Subsurface.anisotropyG, m.Subsurface.stepBudget, 256, c, crng, out wasCut, out st);
                total++; steps += st;
                if (wasCut) cut++;
            }
            double frac = (double)cut / Math.Max(total, 1);
            string detail = string.Format("budget {0} steps: {1:F3} % of {2} walks cut; average {3:F0} steps per walk", m.Subsurface.stepBudget, frac * 100.0, total, (double)steps / Math.Max(total, 1));
            if (name == "Transmissive_Skin") Check("L5 the skin preset's step budget cuts under 0.1 % of the light paths", frac < 1e-3, detail);
            else Info("   " + name.Replace("Transmissive_", "") + " preset", detail);
        }

        // L6 cost: time per frame of the subsurface presets against a milky-glass one (same view, 32 samples per pixel, 256 bounces)
        var costs = new StringBuilder();
        double milkyMs = 0.0;
        foreach (string name in new[] { "Transmissive_CloudyIce", "Transmissive_Skin", "Transmissive_CandleWax", "Transmissive_Marble" })
        {
            MT m = Find<MT>(name);
            if (m == null) continue;
            double ms = FrameMilliseconds(m, ground);
            if (name == "Transmissive_CloudyIce") milkyMs = ms;
            costs.AppendFormat("{0} {1:F1} ms ({2:F1} x cloudy ice), ", name.Replace("Transmissive_", ""), ms, ms / Math.Max(milkyMs, 1e-3));
        }
        Info("L6 cost per frame (96 x 96 pixels, 32 samples = 295,000 paths, sky light)", costs.ToString().TrimEnd(' ', ','));

        // L7 the other new capabilities against the same base without them (same view, the sphere light on, so light sampling runs)
        var pairs = new[]
        {
            new[] { "Conductor_BrushedSteel", "Conductor_RawSteel" }, new[] { "Dielectric_Velvet", "Dielectric_PaintedWall" },
            new[] { "Dielectric_WovenCotton", "Dielectric_PaintedWall" }, new[] { "Dielectric_OilSlick", "Dielectric_PaintedWall" },
            new[] { "Transmissive_SoapBubble", "Transmissive_Glass" }
        };
        var other = new StringBuilder();
        foreach (string[] pr in pairs)
        {
            MB m = FindMaterial(pr[0]), baseM = FindMaterial(pr[1]);
            if (m == null || baseM == null) continue;
            double ms = FrameMilliseconds(m, ground, true), bms = FrameMilliseconds(baseM, ground, true);
            other.AppendFormat("{0} {1:F2} ms vs {2} {3:F2} ms ({4:F2} x); ", pr[0].Substring(pr[0].IndexOf('_') + 1), ms, pr[1].Substring(pr[1].IndexOf('_') + 1), bms, ms / Math.Max(bms, 1e-3));
        }
        Info("L7 cost per frame of the other capabilities against their base (same view, sphere light on)", other.ToString().TrimEnd(' ', ';'));
    }

    // The validation sphere under the gradient sky, 1024 samples per pixel, 256 bounces: the linear image
    private static Vector4[] RenderSphereImage(MT m, MD ground)
    {
        using (var rig = SphereRig(m, ground, so => { GradientSky(so, GradZen, GradHor, GradBelow); Samples(so, 32, 256); }))
        {
            rig.Frames(32);
            return rig.Read();
        }
    }


    private static double FrameMilliseconds(MB m, MD ground, bool lamp = false)
    {
        using (var rig = SphereRig(m, ground, so =>
        {
            GradientSky(so, GradZen, GradHor, GradBelow);
            Samples(so, 32, 256);
            if (lamp)
            {
                so.FindProperty("lightEnabled").boolValue = true;
                so.FindProperty("lightPositionMM").vector3Value = new Vector3(-30.0f, 40.0f, -40.0f);
                so.FindProperty("lightRadiusMM").floatValue = 10.0f;
                so.FindProperty("lightRadiance").floatValue = 20.0f;
            }
        }))
        {
            rig.Frames(2);
            rig.Read();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            rig.Frames(64);
            rig.Read();
            return watch.Elapsed.TotalMilliseconds / 64.0;
        }
    }

    private static double SubsurfaceWalkTwin(Vector3 o3, Vector3 d3, double n, double sigS, double sigA, double g, int budget, int maxB, int color, System.Random rng, out bool cut)
    {
        int steps;
        return SubsurfaceWalkTwin(o3, d3, n, sigS, sigA, g, budget, maxB, color, rng, out cut, out steps);
    }

    // One path of an independent C# twin for a smooth subsurface sphere (SphereCenter, SphereRadius) under the gradient sky, one
    // color: Fresnel choice at the surface (Snell refraction, total internal reflection), free flights with extinction sigS +
    // sigA per scene unit, survival with probability albedo at each scattering, Henyey-Greenstein directions, the same step
    // budget and bounce limit as the GPU. The radiance factors (1/n^2 in, n^2 out) cancel for every path that leaves.
    private static double SubsurfaceWalkTwin(Vector3 o3, Vector3 d3, double n, double sigS, double sigA, double g, int budget, int maxB, int color, System.Random rng, out bool cut, out int steps)
    {
        cut = false;
        steps = 0;
        double cx = SphereCenter.x, cy = SphereCenter.y, cz = SphereCenter.z, R = SphereRadius;
        double ox = o3.x, oy = o3.y, oz = o3.z, dx = d3.x, dy = d3.y, dz = d3.z;
        { double l0 = Math.Sqrt(dx * dx + dy * dy + dz * dz); dx /= l0; dy /= l0; dz /= l0; }
        double t;
        if (!TwinSphere(ox, oy, oz, dx, dy, dz, cx, cy, cz, R, 1e30, out t)) return GradSky(new Vector3((float)dx, (float)dy, (float)dz))[color];
        double px = ox + t * dx, py = oy + t * dy, pz = oz + t * dz;
        double nx = (px - cx) / R, ny = (py - cy) / R, nz = (pz - cz) / R;
        double cosI = -(nx * dx + ny * dy + nz * dz);
        if (rng.NextDouble() < MM.FresnelExact(cosI, n))
        {
            dx += 2.0 * cosI * nx; dy += 2.0 * cosI * ny; dz += 2.0 * cosI * nz;
            return GradSky(new Vector3((float)dx, (float)dy, (float)dz))[color];
        }
        double tx, ty, tz;
        MM.Refract(dx, dy, dz, nx, ny, nz, 1.0 / n, out tx, out ty, out tz);
        double tl = Math.Sqrt(tx * tx + ty * ty + tz * tz);
        dx = tx / tl; dy = ty / tl; dz = tz / tl;
        double sigT = sigS + sigA, albedo = sigT > 0.0 ? sigS / sigT : 0.0;
        int bounces = 1;
        while (true)
        {
            // distance to the surface from inside (far root)
            double qx = px - cx, qy = py - cy, qz = pz - cz;
            double b = qx * dx + qy * dy + qz * dz, cc = qx * qx + qy * qy + qz * qz - R * R;
            double tExit = -b + Math.Sqrt(Math.Max(b * b - cc, 0.0));
            double s = -Math.Log(1.0 - rng.NextDouble()) / Math.Max(sigT, 1e-12);
            if (s < tExit)
            {
                px += s * dx; py += s * dy; pz += s * dz;
                if (++steps > budget) { cut = true; return 0.0; }
                if (rng.NextDouble() >= albedo) return 0.0;   // absorbed
                double ct = MM.SampleHGCos(g, rng.NextDouble()), st = Math.Sqrt(Math.Max(1.0 - ct * ct, 0.0)), ph = 2.0 * Math.PI * rng.NextDouble();
                double ux, uy, uz, wx, wy, wz;
                AM.BuildFrame(dx, dy, dz, out ux, out uy, out uz, out wx, out wy, out wz);
                double ndx = st * Math.Cos(ph) * ux + st * Math.Sin(ph) * wx + ct * dx;
                double ndy = st * Math.Cos(ph) * uy + st * Math.Sin(ph) * wy + ct * dy;
                double ndz = st * Math.Cos(ph) * uz + st * Math.Sin(ph) * wz + ct * dz;
                double nl = Math.Sqrt(ndx * ndx + ndy * ndy + ndz * ndz);
                dx = ndx / nl; dy = ndy / nl; dz = ndz / nl;
                continue;
            }
            px += tExit * dx; py += tExit * dy; pz += tExit * dz;
            if (++bounces > maxB) return 0.0;
            double mx = -(px - cx) / R, my = -(py - cy) / R, mz = -(pz - cz) / R;   // inward normal: faces the ray
            double ci = -(mx * dx + my * dy + mz * dz);
            if (rng.NextDouble() < MM.FresnelExact(ci, 1.0 / n))
            {
                dx += 2.0 * ci * mx; dy += 2.0 * ci * my; dz += 2.0 * ci * mz;
                double rl = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                dx /= rl; dy /= rl; dz /= rl;
                continue;
            }
            MM.Refract(dx, dy, dz, mx, my, mz, n, out tx, out ty, out tz);
            tl = Math.Sqrt(tx * tx + ty * ty + tz * tz);
            return GradSky(new Vector3((float)(tx / tl), (float)(ty / tl), (float)(tz / tl)))[color];
        }
    }
}
