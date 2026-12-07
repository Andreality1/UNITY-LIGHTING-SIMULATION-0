using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

// LIGHTING_SIMULATION_0: standalone lighting simulation (template), separate from the mouse sensor renderer.
//   Renderer:  MainLight_LIGHTING_SIMULATION_0.cs (this, on the camera) + CompuLight_LIGHTING_SIMULATION_0.compute (path tracer)
//   Materials: one asset file per material (folder LightingMaterials), made from MaterialDielectric_LIGHTING_SIMULATION_0.cs
//              (base rules: MaterialBase_LIGHTING_SIMULATION_0.cs). Formulas: Material_LIGHTING_SIMULATION_0.hlsl (shader)
//              and MaterialMath_LIGHTING_SIMULATION_0.cs (C# twin, precomputed tables and validation numbers).
//   Setup: add this component to the camera. The Lighting Shader fills itself from the project. Disable any other renderer
//          on the same camera (e.g. Main_LIGHTING_SIMULATION_0): only one should draw.
//   Sphere library: the Sphere Library list below. One entry per sphere, each with its own material (empty = plain default).
//          Nothing else gets a material: the floor is plain unless its slots are filled by hand.
//   Scale: every Inspector value is in mm, 1 scene unit = 10 mm (same as the mouse sensor project, so they can be merged).
[RequireComponent(typeof(Camera))]
public class MainLight_LIGHTING_SIMULATION_0 : MonoBehaviour
{
    public enum SceneLayout { Row, RoughnessSweep, Custom }
    public enum ViewMode { Full = 0, DiffuseOnly = 1, SpecularOnly = 2, FresnelAtView = 3, Normals = 4, BodyAlbedo = 5, SpecularReflectance = 6 }
    public enum ToneMapping { ACES = 0, Reinhard = 1, None = 2 }

    [System.Serializable]
    public class SphereEntry
    {
        public string name = "Sphere";
        public Vector3 centerMM = new Vector3(0.0f, 1.5f, 8.0f);
        [Min(0.01f)] public float radiusMM = 1.5f;
        public MaterialBase_LIGHTING_SIMULATION_0 material;
    }

    // Must match SphereData in CompuLight_LIGHTING_SIMULATION_0.compute (32 bytes)
    [StructLayout(LayoutKind.Sequential)]
    private struct SphereGpu
    {
        public Vector3 center; public float radius;
        public int material;
        public float kind;          // 0 object sphere, 1 air bubble, 2 crack (thin air disc)
        public float theta, phi;    // crack normal angles. Object sphere: theta = its index in the light list + 1 when it glows
    }
    private const int SphereStride = 32;

    // Must match LSLight in CompuLight_LIGHTING_SIMULATION_0.compute (32 bytes). The lamp first (when on), then every
    // library sphere whose material glows at its surface.
    [StructLayout(LayoutKind.Sequential)]
    private struct LightGpu
    {
        public Vector3 center; public float radius;
        public Vector3 radiance;    // the lamp: its radiance; a glowing sphere: its peak radiance (used to pick lights)
        public int material;        // -1 = the lamp
    }
    private const int LightStride = 32;

    [Header("Dependencies")]
    [Tooltip("CompuLight_LIGHTING_SIMULATION_0.compute")]
    [SerializeField] private ComputeShader lightingShader;

    [Header("Scene (mm)")]
    [Tooltip("Custom (default): the Sphere Library list below. Row: one sphere per material in Row Materials. Roughness Sweep: one material, roughness from low to high.")]
    [SerializeField] private SceneLayout layout = SceneLayout.Custom;
    [Tooltip("Row and Roughness Sweep: the row of spheres along X sits on the ground, centered at this X, Z.")]
    [SerializeField] private Vector2 rowCenterXZMM = new Vector2(0.0f, 8.0f);
    [SerializeField, Min(0.01f)] private float rowSphereRadiusMM = 1.5f;
    [SerializeField, Min(0.0f)] private float rowGapMM = 1.0f;

    [Header("Row (layout = Row)")]
    [Tooltip("Material asset files, one sphere each, left to right. Empty slot = default dielectric.")]
    [SerializeField] private List<MaterialBase_LIGHTING_SIMULATION_0> rowMaterials = new List<MaterialBase_LIGHTING_SIMULATION_0>();

    [Header("Roughness Sweep (layout = Roughness Sweep)")]
    [SerializeField, Range(2, 9)] private int sweepCount = 5;
    [SerializeField, Range(0.0f, 1.0f)] private float sweepRoughnessMin = 0.05f;
    [SerializeField, Range(0.0f, 1.0f)] private float sweepRoughnessMax = 1.0f;
    [Tooltip("Dielectric asset to sweep. Its roughness is replaced by the sweep values (the asset itself is not changed).")]
    [SerializeField] private MaterialDielectric_LIGHTING_SIMULATION_0 sweepMaterial;

    [Header("Sphere Library (layout = Custom)")]
    [Tooltip("One entry per sphere, each with its own material. Empty material = plain default. Only these spheres are drawn.")]
    [SerializeField] private List<SphereEntry> customSpheres = new List<SphereEntry>();

    [Header("Ground Plane (infinite)")]
    [SerializeField] private bool groundEnabled = true;
    [SerializeField] private float groundHeightMM = 0.0f;
    [Tooltip("Material of the floor. Empty = plain default. The viewer never fills this slot by itself.")]
    [SerializeField] private MaterialBase_LIGHTING_SIMULATION_0 groundMaterial;
    [Tooltip("Material of every second checker square. Empty = plain ground.")]
    [SerializeField] private MaterialBase_LIGHTING_SIMULATION_0 groundCheckerMaterial;
    [Tooltip("Checker square size. 0 = plain. Two materials make reflections on the ground easy to see.")]
    [SerializeField, Min(0.0f)] private float groundCheckerMM = 2.0f;

    [Header("Light (sphere light)")]
    [SerializeField] private bool lightEnabled = true;
    [SerializeField] private Vector3 lightPositionMM = new Vector3(-8.0f, 25.0f, 4.0f);
    [SerializeField, Min(0.01f)] private float lightRadiusMM = 3.0f;
    [SerializeField] private Color lightColor = Color.white;
    [Tooltip("Emitted radiance of the light surface (linear). A surface facing the light gets irradiance = radiance x pi x (radius / distance)^2.")]
    [SerializeField, Min(0.0f)] private float lightRadiance = 100.0f;

    [Header("Sky (environment)")]
    [SerializeField] private Color skyZenith = new Color(0.30f, 0.40f, 0.60f, 1.0f);
    [SerializeField] private Color skyHorizon = new Color(0.85f, 0.85f, 0.85f, 1.0f);
    [SerializeField] private Color skyBelow = new Color(0.10f, 0.10f, 0.10f, 1.0f);
    [SerializeField, Min(0.0f)] private float skyIntensity = 0.5f;

    [Header("Validation")]
    [Tooltip("Full = all light. Diffuse Only / Specular Only = one part. Fresnel At View, Normals, Body Albedo, Specular Reflectance = data views: the pixel value is the number itself (0.04 = 4 %), no tone mapping.")]
    [SerializeField] private ViewMode viewMode = ViewMode.Full;
    [Tooltip("White furnace test: sky of radiance 1 in every direction, no light, no ground, no tone mapping, exposure 1. A material that keeps all the energy vanishes into the background; darker = energy lost. Compare with White Furnace in each material asset.")]
    [SerializeField] private bool furnaceTest = false;
    [Tooltip("During the furnace test, set every body albedo to 1.")]
    [SerializeField] private bool furnaceWhiteAlbedo = true;

    [Header("Rendering")]
    [SerializeField, Range(1, 32)] private int samplesPerFrame = 4;
    [Tooltip("Most surface scatterings per path. 1 = direct light and sky light only; more = light bouncing between objects too (see the validation report for how much light each value keeps). Glass, water and ice need about 32: light can reflect many times inside them before it leaves.")]
    [SerializeField, Range(1, 64)] private int maxBounces = 4;
    [Tooltip("Stop adding samples after this many frames (the image stays). 0 = never stop.")]
    [SerializeField, Min(0)] private int maxFrames = 0;
    [SerializeField] private ToneMapping toneMapping = ToneMapping.ACES;
    [SerializeField, Min(0.0f)] private float exposure = 1.0f;
    [Tooltip("Largest radiance of one sample. 0 = off (unbiased). A value hides rare bright pixels but darkens highlights a little.")]
    [SerializeField, Min(0.0f)] private float fireflyClamp = 0.0f;

    [Header("Results (calculated - edits are ignored)")]
    [SerializeField] private string status;
    [SerializeField] private int framesAccumulated;
    [SerializeField] private int samplesPerPixel;
    [SerializeField] private string[] sceneObjects;
    [SerializeField] private string[] materialsInUse;

    private const float MmToUnit = 0.1f;   // 1 scene unit = 10 mm

    private Camera _camera;
    private RenderTexture _accum;
    private RenderTexture _result;
    private ComputeBuffer _sphereBuffer, _materialBuffer, _tableBuffer, _capsBuffer, _lightBuffer, _filmBuffer;
    private bool _tiled;                 // a subsurface material is in the scene: render in tiles (see Dispatch)
    private const int TileSize = 256;
    private readonly List<SphereGpu> _spheres = new List<SphereGpu>();
    private readonly List<LightGpu> _lights = new List<LightGpu>();
    private readonly List<string> _sphereNames = new List<string>();
    private readonly List<MaterialBase_LIGHTING_SIMULATION_0> _materials = new List<MaterialBase_LIGHTING_SIMULATION_0>();
    private readonly List<MaterialBase_LIGHTING_SIMULATION_0> _uploadedMaterials = new List<MaterialBase_LIGHTING_SIMULATION_0>();
    private readonly List<int> _uploadedVersions = new List<int>();
    private readonly List<MaterialDielectric_LIGHTING_SIMULATION_0> _sweepVariants = new List<MaterialDielectric_LIGHTING_SIMULATION_0>();
    private int _sweepKey;
    private MaterialDielectric_LIGHTING_SIMULATION_0 _defaultMaterial;
    private int _groundMatA, _groundMatB;
    private bool _sceneDirty = true;
#if UNITY_EDITOR
#endif
    private int _frameIndex;
    private Matrix4x4 _lastCamToWorld, _lastProj;

    private void Start()
    {
        _camera = GetComponent<Camera>();
    }

    private void OnValidate()
    {
        if (sweepRoughnessMax < sweepRoughnessMin) sweepRoughnessMax = sweepRoughnessMin;
        _sceneDirty = true;
        _frameIndex = 0;
    }

#if UNITY_EDITOR
    private void Reset() { FillFromProject(); }

    // Finds only the compute shader. Materials are never placed automatically: they go only where the user puts them.
    [ContextMenu("Fill From Project (compute shader only)")]
    private void FillFromProject()
    {
        if (lightingShader == null) lightingShader = FindAsset<ComputeShader>("CompuLight_LIGHTING_SIMULATION_0", "ComputeShader");
        _sceneDirty = true;
        _frameIndex = 0;
        EditorUtility.SetDirty(this);
    }

    private static T FindAsset<T>(string fileName, string typeName) where T : Object
    {
        foreach (string guid in AssetDatabase.FindAssets(fileName + " t:" + typeName))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (System.IO.Path.GetFileNameWithoutExtension(path) == fileName) return AssetDatabase.LoadAssetAtPath<T>(path);
        }
        return null;
    }
#endif

    // ------------------------------------------------------------------ scene
    private MaterialBase_LIGHTING_SIMULATION_0 DefaultMaterial()
    {
        if (_defaultMaterial == null) _defaultMaterial = MaterialDielectric_LIGHTING_SIMULATION_0.CreateDefault();
        return _defaultMaterial;
    }

    // A coated material brings two hidden helper materials (its coat layer and the base under the coat), a patterned one its
    // second material: they are listed after it so the GPU can reach them by index.
    private int MaterialIndex(MaterialBase_LIGHTING_SIMULATION_0 m)
    {
        if (m == null) m = DefaultMaterial();
        int i = _materials.IndexOf(m);
        if (i >= 0) return i;
        _materials.Add(m);
        i = _materials.Count - 1;
        MaterialDielectric_LIGHTING_SIMULATION_0 coat;
        MaterialBase_LIGHTING_SIMULATION_0 under;
        if (m.GetCoatLayers(out coat, out under))
        {
            MaterialIndex(coat);
            MaterialIndex(under);
        }
        MaterialBase_LIGHTING_SIMULATION_0 second = m.PatternSecond;
        if (second != null) MaterialIndex(second);
        return i;
    }

    private static string CapabilityLabel(MaterialBase_LIGHTING_SIMULATION_0 m)
    {
        if (m == null) return "";
        int f = m.CapabilityFlags;
        string s = "";
        if ((f & MaterialBase_LIGHTING_SIMULATION_0.CapEmission) != 0) s += m.Archetype == 2 ? ", glows inside" : ", glows";
        if ((f & MaterialBase_LIGHTING_SIMULATION_0.CapClearcoat) != 0) s += ", clear coat";
        if ((f & MaterialBase_LIGHTING_SIMULATION_0.CapAnisotropy) != 0) s += ", grain";
        if ((f & MaterialBase_LIGHTING_SIMULATION_0.CapSheen) != 0) s += ", sheen";
        if ((f & MaterialBase_LIGHTING_SIMULATION_0.CapThinFilm) != 0) s += ", thin film";
        if ((f & MaterialBase_LIGHTING_SIMULATION_0.CapSubsurface) != 0) s += ", subsurface";
        if ((f & MaterialBase_LIGHTING_SIMULATION_0.CapPattern) != 0) s += ", pattern";
        return s;
    }

    private void AddSphere(string label, Vector3 centerMM, float radiusMM, MaterialBase_LIGHTING_SIMULATION_0 m)
    {
        int mi = MaterialIndex(m);
        Vector3 c = centerMM * MmToUnit;
        float R = radiusMM * MmToUnit;
        _spheres.Add(new SphereGpu { center = c, radius = R, material = mi });
        string extra = "";
        var mt = m as MaterialTransmissive_LIGHTING_SIMULATION_0;
        if (mt != null && mt.HasInclusions)
        {
            int bubbles, cracks;
            AddInclusions(mt, mi, c, R, out bubbles, out cracks);
            extra = string.Format(", {0} bubbles, {1} cracks", bubbles, cracks);
        }
        if (mt != null && mt.RippleSlopeDeg > 0.0f) extra += string.Format(", ripples {0:F1} deg", mt.RippleSlopeDeg);
        if (mt != null && mt.AbbeNumber > 0.0f) extra += string.Format(", dispersion (Abbe {0:F1})", mt.AbbeNumber);
        extra += CapabilityLabel(_materials[mi]);
        _sphereNames.Add(string.Format("{0}: {1}, center ({2:F1}, {3:F1}, {4:F1}) mm, radius {5:F2} mm{6}",
                                       label, _materials[mi].name, centerMM.x, centerMM.y, centerMM.z, radiusMM, extra));
    }

    private void AddInclusions(MaterialTransmissive_LIGHTING_SIMULATION_0 mt, int mi, Vector3 c, float R, out int bubbles, out int cracks)
    {
        bubbles = 0; cracks = 0;
        foreach (Inclusion inc in Inclusions(mt, c, R))
        {
            _spheres.Add(new SphereGpu { center = inc.center, radius = inc.radius, material = mi, kind = inc.crack ? 2.0f : 1.0f, theta = inc.theta, phi = inc.phi });
            if (inc.crack) cracks++; else bubbles++;
        }
    }

    public struct Inclusion { public Vector3 center; public float radius; public bool crack; public float theta, phi; }

    // Bubbles and cracks of a transmissive material in a sphere (center c, radius R, scene units), placed at random (fixed
    // seed) fully inside the sphere and apart from each other: the path tracer follows one body and one bubble at a time,
    // so inclusions must not overlap. Public so the validation can rebuild exactly the same layout.
    public static List<Inclusion> Inclusions(MaterialTransmissive_LIGHTING_SIMULATION_0 mt, Vector3 c, float R)
    {
        var list = new List<Inclusion>();
        var rng = new System.Random(mt.InclusionSeed);
        var placed = new List<Vector4>();   // xyz center, w radius (bounding)
        for (int pass = 0; pass < 2; pass++)
        {
            int want = pass == 0 ? mt.CrackCount : mt.BubbleCount;
            float r = (pass == 0 ? mt.CrackSize : mt.BubbleSize) * R;
            for (int i = 0; i < want; i++)
            {
                for (int tries = 0; tries < 200; tries++)
                {
                    var p = new Vector3((float)(rng.NextDouble() * 2 - 1), (float)(rng.NextDouble() * 2 - 1), (float)(rng.NextDouble() * 2 - 1));
                    if (p.sqrMagnitude > 1.0f) continue;
                    p *= (R - r) * 0.95f;
                    bool free = true;
                    foreach (var q in placed)
                        if (((Vector3)q - p).magnitude < q.w + r + 0.02f * R) { free = false; break; }
                    if (!free) continue;
                    placed.Add(new Vector4(p.x, p.y, p.z, r));
                    var inc = new Inclusion { center = c + p, radius = r, crack = pass == 0 };
                    if (pass == 0)
                    {
                        inc.theta = Mathf.Acos((float)(rng.NextDouble() * 2 - 1));
                        inc.phi = (float)(rng.NextDouble() * 2 * Mathf.PI);
                    }
                    list.Add(inc);
                    break;
                }
            }
        }
        return list;
    }

    // center of sphere i of n in the row, resting on the ground
    private Vector3 RowCenter(int i, int n, float r)
    {
        float step = 2.0f * r + Mathf.Max(rowGapMM, 0.0f);
        return new Vector3(rowCenterXZMM.x + (i - (n - 1) * 0.5f) * step, groundHeightMM + r, rowCenterXZMM.y);
    }

    private void EnsureSweepVariants()
    {
        var src = sweepMaterial != null ? sweepMaterial : (MaterialDielectric_LIGHTING_SIMULATION_0)DefaultMaterial();
        int key = System.HashCode.Combine(src.GetInstanceID(), src.Version, sweepCount, sweepRoughnessMin, sweepRoughnessMax);
        if (key == _sweepKey && _sweepVariants.Count == sweepCount) return;
        DestroySweepVariants();
        for (int i = 0; i < sweepCount; i++)
        {
            float r = Mathf.Lerp(sweepRoughnessMin, sweepRoughnessMax, sweepCount > 1 ? i / (float)(sweepCount - 1) : 0.0f);
            _sweepVariants.Add(src.CreateRoughnessVariant(r));
        }
        _sweepKey = key;
    }

    private void DestroySweepVariants()
    {
        foreach (var v in _sweepVariants) SafeDestroy(v);
        _sweepVariants.Clear();
    }

    private static void SafeDestroy(Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
    }

    // Rebuilt every frame on the CPU (a few spheres), uploaded only when something changed.
    private void BuildScene()
    {
        _spheres.Clear();
        _sphereNames.Clear();
        _materials.Clear();
        float r = Mathf.Max(rowSphereRadiusMM, 0.01f);

        switch (layout)
        {
            case SceneLayout.Row:
                if (rowMaterials != null)
                    for (int i = 0; i < rowMaterials.Count; i++)
                        AddSphere("Row " + (i + 1), RowCenter(i, rowMaterials.Count, r), r, rowMaterials[i]);
                break;

            case SceneLayout.RoughnessSweep:
                EnsureSweepVariants();
                for (int i = 0; i < _sweepVariants.Count; i++)
                    AddSphere("Sweep " + (i + 1), RowCenter(i, _sweepVariants.Count, r), r, _sweepVariants[i]);
                break;

            default:
                if (customSpheres != null)
                    foreach (var s in customSpheres)
                        if (s != null) AddSphere(s.name, s.centerMM, Mathf.Max(s.radiusMM, 0.01f), s.material);
                break;
        }
        _groundMatA = MaterialIndex(groundMaterial);
        _groundMatB = groundCheckerMaterial != null ? MaterialIndex(groundCheckerMaterial) : _groundMatA;

        // lights: the lamp, then every library sphere that glows at its surface, its own glow or its pattern's (it also gets
        // its light index + 1 in theta; the radiance is the brighter of the two, used only to pick lights).
        // In the furnace test there is no light sampling (glowing surfaces still glow when a path hits them).
        _lights.Clear();
        if (!furnaceTest)
        {
            if (lightEnabled)
            {
                Color lr = lightColor * lightRadiance;
                _lights.Add(new LightGpu { center = lightPositionMM * MmToUnit, radius = Mathf.Max(lightRadiusMM, 0.01f) * MmToUnit,
                                           radiance = new Vector3(lr.r, lr.g, lr.b), material = -1 });
            }
            for (int s = 0; s < _spheres.Count; s++)
            {
                SphereGpu sp = _spheres[s];
                if (sp.kind != 0.0f || !_materials[sp.material].GlowsAtSurfaceAnywhere) continue;
                sp.theta = _lights.Count + 1;
                _spheres[s] = sp;
                _lights.Add(new LightGpu { center = sp.center, radius = sp.radius, radiance = _materials[sp.material].SurfaceRadiancePeak, material = sp.material });
            }
        }

        // materials: upload when the set or any of their values changed
        bool materialsChanged = _materialBuffer == null || _materials.Count != _uploadedMaterials.Count;
        for (int i = 0; !materialsChanged && i < _materials.Count; i++)
            materialsChanged = _materials[i] != _uploadedMaterials[i] || _materials[i].Version != _uploadedVersions[i];
        if (materialsChanged) UploadMaterials();

        UploadLights();   // a few entries: every frame
        if (materialsChanged || _sceneDirty || _sphereBuffer == null)
        {
            UploadSpheres();
            var listing = new List<string>(_sphereNames);
            listing.Add(FloorDescription());
            sceneObjects = listing.ToArray();
            _sceneDirty = false;
            _frameIndex = 0;
        }
    }

    // One line for the floor in Results, so every object's material is visible
    private string FloorDescription()
    {
        if (!groundEnabled) return "Floor: off";
        string main = groundMaterial != null ? groundMaterial.name : "plain default (slot empty)";
        if (groundCheckerMaterial == null || groundCheckerMM <= 0.0f) return "Floor: " + main;
        return string.Format("Floor: {0}, checker {1}, squares {2:F1} mm", main, groundCheckerMaterial.name, groundCheckerMM);
    }

    private void UploadMaterials()
    {
        int n = Mathf.Max(_materials.Count, 1);
        var gpu = new MaterialBase_LIGHTING_SIMULATION_0.Gpu[n];
        var tables = new float[n * MaterialBase_LIGHTING_SIMULATION_0.TableFloatsPerMaterial];
        _uploadedMaterials.Clear();
        _uploadedVersions.Clear();
        materialsInUse = new string[_materials.Count];
        for (int i = 0; i < _materials.Count; i++)
        {
            _materials[i].WriteGpu(ref gpu[i], tables, i * MaterialBase_LIGHTING_SIMULATION_0.TableFloatsPerMaterial);
            _uploadedMaterials.Add(_materials[i]);
            _uploadedVersions.Add(_materials[i].Version);
            materialsInUse[i] = string.Format("{0}: {1}{2}", i, _materials[i].name, CapabilityLabel(_materials[i]));
        }

        // capability records: entry 0 is unused; a material with capabilities gets the flags and its record index in its type
        var caps = new List<MaterialBase_LIGHTING_SIMULATION_0.CapsGpu> { default };
        var film = new List<float>();   // thin-film tables, one after another
        _tiled = false;
        for (int i = 0; i < _materials.Count; i++)
        {
            int flags = _materials[i].CapabilityFlags;
            if (flags == 0) continue;
            MaterialDielectric_LIGHTING_SIMULATION_0 coat;
            MaterialBase_LIGHTING_SIMULATION_0 under;
            int coatIdx = 0, underIdx = 0;
            if (_materials[i].GetCoatLayers(out coat, out under))
            {
                coatIdx = _materials.IndexOf(coat);
                underIdx = _materials.IndexOf(under);
                if (coatIdx < 0 || underIdx < 0) { flags &= ~MaterialBase_LIGHTING_SIMULATION_0.CapClearcoat; coatIdx = 0; underIdx = 0; }
            }
            int patternIdx = 0;
            if ((flags & MaterialBase_LIGHTING_SIMULATION_0.CapPattern) != 0)
            {
                MaterialBase_LIGHTING_SIMULATION_0 second = _materials[i].PatternSecond;
                patternIdx = second != null ? _materials.IndexOf(second) : -1;
                if (patternIdx < 0) { flags &= ~MaterialBase_LIGHTING_SIMULATION_0.CapPattern; patternIdx = 0; }
            }
            if (flags == 0) continue;
            var c = new MaterialBase_LIGHTING_SIMULATION_0.CapsGpu();
            _materials[i].WriteCaps(ref c, coatIdx, underIdx, patternIdx);
            if ((flags & MaterialBase_LIGHTING_SIMULATION_0.CapThinFilm) != 0) { c.filmTable = film.Count; film.AddRange(_materials[i].FilmTable); }
            if ((flags & MaterialBase_LIGHTING_SIMULATION_0.CapSubsurface) != 0) _tiled = true;
            gpu[i].type |= (flags << 8) | (caps.Count << 16);
            caps.Add(c);
        }

        if (_materialBuffer == null || _materialBuffer.count != n)
        {
            _materialBuffer?.Release();
            _materialBuffer = new ComputeBuffer(n, MaterialBase_LIGHTING_SIMULATION_0.GpuStride);
            _tableBuffer?.Release();
            _tableBuffer = new ComputeBuffer(n * MaterialBase_LIGHTING_SIMULATION_0.TableFloatsPerMaterial, sizeof(float));
        }
        _materialBuffer.SetData(gpu);
        _tableBuffer.SetData(tables);
        if (_capsBuffer == null || _capsBuffer.count != caps.Count)
        {
            _capsBuffer?.Release();
            _capsBuffer = new ComputeBuffer(caps.Count, MaterialBase_LIGHTING_SIMULATION_0.CapsStride);
        }
        _capsBuffer.SetData(caps);
        if (film.Count == 0) film.Add(0.0f);
        if (_filmBuffer == null || _filmBuffer.count != film.Count)
        {
            _filmBuffer?.Release();
            _filmBuffer = new ComputeBuffer(film.Count, sizeof(float));
        }
        _filmBuffer.SetData(film);
    }

    private void UploadLights()
    {
        int n = Mathf.Max(_lights.Count, 1);
        if (_lightBuffer == null || _lightBuffer.count != n)
        {
            _lightBuffer?.Release();
            _lightBuffer = new ComputeBuffer(n, LightStride);
        }
        if (_lights.Count > 0) _lightBuffer.SetData(_lights);
        else _lightBuffer.SetData(new LightGpu[1]);
    }

    private void UploadSpheres()
    {
        int n = Mathf.Max(_spheres.Count, 1);
        if (_sphereBuffer == null || _sphereBuffer.count != n)
        {
            _sphereBuffer?.Release();
            _sphereBuffer = new ComputeBuffer(n, SphereStride);
        }
        if (_spheres.Count > 0) _sphereBuffer.SetData(_spheres);
        else _sphereBuffer.SetData(new SphereGpu[1]);
    }

    // ------------------------------------------------------------------ rendering
    private void EnsureTextures(int width, int height)
    {
        if (_result != null && _result.width == width && _result.height == height) return;
        if (_result != null) _result.Release();
        if (_accum != null) _accum.Release();
        _result = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { enableRandomWrite = true };
        _result.Create();
        _accum = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { enableRandomWrite = true };
        _accum.Create();
        _frameIndex = 0;
    }

    private void OnRenderImage(RenderTexture source, RenderTexture destination)
    {
        // The GPU reads each record at a fixed stride. If a C# struct differs in size from its stride, every field would come
        // from the wrong place, so nothing is rendered until the sizes agree.
        if (Marshal.SizeOf(typeof(MaterialBase_LIGHTING_SIMULATION_0.CapsGpu)) != MaterialBase_LIGHTING_SIMULATION_0.CapsStride
            || Marshal.SizeOf(typeof(MaterialBase_LIGHTING_SIMULATION_0.Gpu)) != MaterialBase_LIGHTING_SIMULATION_0.GpuStride)
        {
            status = "Material record sizes differ from CapsStride or GpuStride: rendering stopped.";
            Graphics.Blit(source, destination);
            return;
        }
        if (lightingShader == null)
        {
            status = "Lighting Shader is empty: drag CompuLight_LIGHTING_SIMULATION_0.compute into it.";
            Graphics.Blit(source, destination);
            return;
        }
        status = "OK";
        if (_camera == null) _camera = GetComponent<Camera>();

        EnsureTextures(source.width, source.height);
        BuildScene();

        // restart the average when the camera moves (compared directly, so other scripts using transform.hasChanged are not affected)
        Matrix4x4 camToWorld = _camera.cameraToWorldMatrix;
        Matrix4x4 proj = _camera.projectionMatrix;
        if (camToWorld != _lastCamToWorld || proj != _lastProj)
        {
            _lastCamToWorld = camToWorld;
            _lastProj = proj;
            _frameIndex = 0;
        }

        if (maxFrames > 0 && _frameIndex >= maxFrames)
        {
            Graphics.Blit(_result, destination);   // finished: keep showing the last image
            return;
        }
        _frameIndex++;
        framesAccumulated = _frameIndex;
        samplesPerPixel = _frameIndex * samplesPerFrame;

        ComputeShader cs = lightingShader;
        int k = cs.FindKernel("CSMain");

        cs.SetBuffer(k, "_Spheres", _sphereBuffer);
        cs.SetInt("_SphereCount", _spheres.Count);
        cs.SetBuffer(k, "_LS_Materials", _materialBuffer);
        cs.SetBuffer(k, "_LS_MaterialTables", _tableBuffer);
        cs.SetBuffer(k, "_LS_Caps", _capsBuffer);
        cs.SetBuffer(k, "_Lights", _lightBuffer);
        cs.SetBuffer(k, "_LS_FilmTables", _filmBuffer);
        cs.SetInt("_LightCount", _lights.Count);

        cs.SetFloat("_GroundEnabled", groundEnabled && !furnaceTest ? 1.0f : 0.0f);
        cs.SetFloat("_GroundY", groundHeightMM * MmToUnit);
        cs.SetInt("_GroundMatA", _groundMatA);
        cs.SetInt("_GroundMatB", _groundMatB);
        cs.SetFloat("_GroundChecker", Mathf.Max(groundCheckerMM, 0.0f) * MmToUnit);
        cs.SetFloat("_FurnaceWhite", furnaceTest && furnaceWhiteAlbedo ? 1.0f : 0.0f);

        cs.SetFloat("_LightEnabled", lightEnabled && !furnaceTest ? 1.0f : 0.0f);
        cs.SetVector("_LightSphere", new Vector4(lightPositionMM.x, lightPositionMM.y, lightPositionMM.z, Mathf.Max(lightRadiusMM, 0.01f)) * MmToUnit);
        cs.SetVector("_LightRadiance", (Vector4)(lightColor * lightRadiance));

        cs.SetVector("_SkyZenith", (Vector4)(skyZenith * skyIntensity));
        cs.SetVector("_SkyHorizon", (Vector4)(skyHorizon * skyIntensity));
        cs.SetVector("_SkyBelow", (Vector4)(skyBelow * skyIntensity));
        cs.SetFloat("_Furnace", furnaceTest ? 1.0f : 0.0f);

        int lobes = viewMode == ViewMode.DiffuseOnly ? 1 : viewMode == ViewMode.SpecularOnly ? 2 : 3;
        cs.SetInt("_MaxBounces", Mathf.Clamp(maxBounces, 1, 256));   // the Inspector stops at 64; validation may ask for more
        cs.SetInt("_SamplesPerFrame", Mathf.Clamp(samplesPerFrame, 1, 32));
        cs.SetInt("_FrameIndex", _frameIndex);
        cs.SetInt("_Seed", _frameIndex * 7919 + Time.frameCount);
        cs.SetInt("_ViewMode", (int)viewMode);
        cs.SetInt("_Lobes", lobes);
        cs.SetFloat("_Exposure", furnaceTest ? 1.0f : exposure);
        cs.SetInt("_ToneMap", furnaceTest ? (int)ToneMapping.None : (int)toneMapping);
        cs.SetFloat("_FireflyClamp", fireflyClamp);

        cs.SetMatrix("_CameraToWorld", camToWorld);
        cs.SetMatrix("_CameraInverseProjection", proj.inverse);
        cs.SetTexture(k, "_Accum", _accum);
        cs.SetTexture(k, "_Result", _result);

        Dispatch(cs, k);
        Graphics.Blit(_result, destination);
    }

    // Subsurface paths take hundreds of steps. One dispatch over the whole image can then run long enough for Windows to
    // reset the graphics driver (about 2 s), so the image is then rendered in tiles, each submitted on its own. Every pixel
    // gets the same random numbers either way: the image is identical.
    private void Dispatch(ComputeShader cs, int k)
    {
        int w = _result.width, h = _result.height;
        int tileW = _tiled ? TileSize : w, tileH = _tiled ? TileSize : h;
        for (int y = 0; y < h; y += tileH)
            for (int x = 0; x < w; x += tileW)
            {
                cs.SetInt("_TileX", x);
                cs.SetInt("_TileY", y);
                cs.Dispatch(k, Mathf.CeilToInt(Mathf.Min(tileW, w - x) / 8.0f), Mathf.CeilToInt(Mathf.Min(tileH, h - y) / 8.0f), 1);
                if (_tiled) GL.Flush();
            }
    }

    private void OnDisable()
    {
        if (_result != null) { _result.Release(); _result = null; }
        if (_accum != null) { _accum.Release(); _accum = null; }
        _sphereBuffer?.Release(); _sphereBuffer = null;
        _materialBuffer?.Release(); _materialBuffer = null;
        _tableBuffer?.Release(); _tableBuffer = null;
        _capsBuffer?.Release(); _capsBuffer = null;
        _lightBuffer?.Release(); _lightBuffer = null;
        _filmBuffer?.Release(); _filmBuffer = null;
        _uploadedMaterials.Clear();
        _uploadedVersions.Clear();
        DestroySweepVariants();
        SafeDestroy(_defaultMaterial);
        _defaultMaterial = null;
        _sceneDirty = true;
        _frameIndex = 0;
    }
}
