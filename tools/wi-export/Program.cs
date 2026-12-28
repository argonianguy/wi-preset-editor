// wi-export: exports Wicked Island's character (mesh + morphs, skin textures, hairstyles) for the
// preset editor. Linux-native via CUE4Parse. Needs tools/.cache/WickedIsland.usmap (dumped with UE4SS).
//
//   dotnet run -- all [--out <dir>]         body + textures + all hairstyles + catalog.json (default dir: models)
//   (any command) --game <folder>           the game's install folder, if it isn't found through Steam
//   dotnet run -- body [--mesh <path>] [--out <file.glb>] [--all-morphs] [--list]
//   dotnet run -- pose [--out <dir>]         skin weights, static pose and menu animation into an existing catalog.json
//   dotnet run -- animinfo <anim sequence>   frames, additive type, curves, moving bones
//   dotnet run -- dump <asset>               print an asset's exports as JSON
//   dotnet run -- meshinfo <skeletal mesh>   bounds, skeleton, materials
//   dotnet run -- refs <text> [folder]       find packages referencing <text>
//   dotnet run -- namescan <file> [folder]  which packages name each line of <file> (exact)
//   dotnet run -- ls <folder>                list packages in a folder
//   dotnet run -- tex <texture> [outDir]     decode one texture to PNG
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Newtonsoft.Json;

const string BodyMesh = "/Game/_Game/Models/Character/BaseFemale/UE5/SM_BaseFemale_UE5_Optimized";
const string CustomizationBp = "/Game/Blueprints/Components/CustomizationComponent";

var cmd = args.Length > 0 && !args[0].StartsWith("--") ? args[0] : "body";
var rest = args.SkipWhile(a => a == cmd).ToArray();
string? Opt(string name) { int i = Array.IndexOf(rest, name); return i >= 0 && i + 1 < rest.Length ? rest[i + 1] : null; }
bool Flag(string name) => rest.Contains(name);
var modelsDir = Game.ModelsDir;

Game.Override = Opt("--game");
CUE4Parse.FileProvider.DefaultFileProvider provider;
try { provider = Game.Mount(); }
catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { Console.Error.WriteLine(e.Message); return 1; }
switch (cmd)
{
    case "dump": return Inspect.Dump(provider, rest[0]);
    case "meshinfo": return Inspect.MeshInfo(provider, rest[0]);
    case "refs": return Inspect.Refs(provider, rest[0], rest.Length > 1 ? rest[1] : "WickedIsland/Content/Blueprints");
    case "morphinfo": return Inspect.MorphInfo(provider, rest[0], rest[1]);
    case "namescan": return Inspect.NameScan(provider, rest[0], rest.Length > 1 ? rest[1] : "WickedIsland/Content");
    case "ls": return Inspect.Ls(provider, rest[0]);
    case "names": return Inspect.Names(provider, rest[0]);
    case "animinfo": return Inspect.AnimInfo(provider, rest[0]);
    case "tex":   // tex <texture asset> [outDir]: decode one texture to PNG (inspection)
        Console.WriteLine(new TextureStore(provider, rest.Length > 1 ? rest[1] : ".", 4096).Export(rest[0], png: true) ?? "failed");
        return 0;
    case "body": return ExportBodyOnly();
    case "pose": return ExportPoseOnly(Opt("--out") ?? modelsDir);
    case "all": return ExportAll(Opt("--out") ?? modelsDir);
    default: Console.Error.WriteLine($"unknown command {cmd}"); return 2;
}

// ---------------------------------------------------------------------------------------------
HashSet<string> PresetMorphNames()
{
    var wanted = new HashSet<string>();
    foreach (var dir in new[] { Game.GameDir, Game.SavedDir })
    {
        if (!Directory.Exists(dir)) continue;
        foreach (var f in Directory.GetFiles(dir, "*.json"))
        {
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(f).TrimStart('﻿')) as JsonObject;
                foreach (var set in new[] { "currentMorphs", "longTermMorphs" })
                    if (root?[set] is JsonObject o) foreach (var kv in o) wanted.Add(MeshExport.Norm(kv.Key));
            }
            catch (System.Text.Json.JsonException) { }
        }
    }
    return wanted;
}

// Returns the exported morphs' names.
HashSet<string> WriteBody(string meshAsset, string outPath, bool allMorphs)
{
    var mesh = MeshExport.LoadSkeletal(provider, meshAsset);
    var ex = MeshExport.Extract(mesh);
    var wanted = PresetMorphNames();
    // Presets also use the game's slider labels as keys ("body athletic" = "Fitness Size"): resolve them.
    var labelToMorph = MorphLabels().GroupBy(kv => MeshExport.Norm(kv.Value)).ToDictionary(g => g.Key, g => MeshExport.Norm(g.First().Key));
    var resolved = wanted.Select(w => labelToMorph.TryGetValue(w, out var m) ? m : w).ToHashSet();
    // plus the morphs the menu animation's curves drive (blinks, breathing)
    var animMorphs = Anim.CurveMorphs.Select(MeshExport.Norm).ToHashSet();
    var morphs = MeshExport.Morphs(mesh, ex.Mesh.VertexCount, n => allMorphs || resolved.Contains(MeshExport.Norm(n)) || wanted.Contains(MeshExport.Norm(n)) || animMorphs.Contains(MeshExport.Norm(n)));
    var onMesh = MeshExport.MorphNames(mesh).Select(MeshExport.Norm).ToHashSet();
    var missing = wanted.Where(w => !onMesh.Contains(w) && !(labelToMorph.TryGetValue(w, out var m) && onMesh.Contains(m))).OrderBy(x => x).ToList();
    Console.WriteLine($"{mesh.Name}: {ex.Mesh.VertexCount} verts, {ex.Mesh.Sections.Count} sections, {mesh.MorphTargets.Length} morphs, exporting {morphs.Count}");
    Console.WriteLine($"  preset morph keys: {wanted.Count}, resolved on mesh (directly or via game label): {wanted.Count - missing.Count}");
    if (missing.Count > 0) Console.WriteLine($"  unresolved (no such morph in the game either): {string.Join(", ", missing)}");
    Glb.Write(outPath, mesh.Name, ex.Mesh, morphs);
    Console.WriteLine($"  wrote {outPath} ({new FileInfo(outPath).Length / 1048576.0:F1} MB)");
    ex.Dto.Dispose();
    return morphs.Select(m => m.Name).ToHashSet();
}

int ExportBodyOnly()
{
    var meshAsset = Opt("--mesh") ?? BodyMesh;
    if (Flag("--list"))
    {
        foreach (var n in MeshExport.MorphNames(MeshExport.LoadSkeletal(provider, meshAsset))) Console.WriteLine(n);
        return 0;
    }
    var outPath = Opt("--out") ?? Path.Combine(modelsDir, Path.GetFileName(Game.PackagePath(meshAsset)) + ".glb");
    WriteBody(meshAsset, outPath, Flag("--all-morphs"));
    return 0;
}

// Poses for the editor (Pose.cs; the list is Pose.GamePoses) and the customization screen's animation (Anim.cs,
// read from ABP_MenuChar) as skin.anim.
JsonObject WritePoses(string outDir)
{
    var mesh = MeshExport.LoadSkeletal(provider, BodyMesh);
    using var dto = MeshExport.Extract(mesh).Dto;
    var baseName = Path.GetFileName(Game.PackagePath(BodyMesh));
    var skin = Pose.Write(provider, mesh, dto, outDir, baseName + "_skin.bin", Pose.GamePoses);
    try
    {
        var (idles, blinks, loops) = Anim.ReadBlueprint(provider, Defaults(Anim.MenuAbp));
        Console.WriteLine($"  {Path.GetFileName(Anim.MenuAbp)}: idles {string.Join(", ", idles.Select(e => $"{Path.GetFileName(e.Path)} {e.Chance}"))}; blinks {blinks.Count}; loops {string.Join(", ", loops.Select(Path.GetFileName))}");
        var check = skin["poses"]?["idle"]?["matrices"]?.AsArray().Select(v => v!.GetValue<float>()).ToArray();
        skin["anim"] = Anim.Write(provider, mesh, outDir, baseName + "_anim.bin", idles, blinks, loops, check);
    }
    catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
    {
        Console.WriteLine($"  animation skipped: the ACL native library is missing ({e.Message}); build CUE4Parse-Natives (see tools/wi-export/build-natives.sh)");
    }
    return skin;
}

// pose [--out dir]: only the skin + poses, written into an existing catalog.json
int ExportPoseOnly(string outDir)
{
    var catPath = Path.Combine(outDir, "catalog.json");
    var catalog = JsonNode.Parse(File.ReadAllText(catPath))!.AsObject();
    catalog["skin"] = WritePoses(outDir);
    File.WriteAllText(catPath, catalog.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"  updated {catPath}");
    return 0;
}

// The game's slider labels: morph target name -> label (CustomizationComponent "Morph Names")
Dictionary<string, string> MorphLabels()
{
    var r = new Dictionary<string, string>();
    if (Defaults(CustomizationBp)["Morph Names"] is JsonArray names)
        foreach (var kv in names)
            if (kv?["Key"]?.GetValue<string>() is { } k && kv["Value"]?.GetValue<string>() is { } v) r.TryAdd(k, v);
    return r;
}

// CDO properties of a Blueprint class, as JSON (handles maps / soft paths / names with spaces uniformly)
JsonObject Defaults(string bpPackage)
{
    var pkg = provider.LoadPackage(Game.PackagePath(bpPackage) + ".uasset");
    var json = JsonNode.Parse(JsonConvert.SerializeObject(pkg.GetExports()))!.AsArray();
    var cdo = json.FirstOrDefault(e => e?["Name"]?.GetValue<string>()?.StartsWith("Default__") == true)
              ?? json.First(e => e?["Properties"] != null);
    return cdo!["Properties"]!.AsObject();
}
static string RefPath(JsonNode? n) => n?["AssetPathName"]?.GetValue<string>() ?? n?["ObjectPath"]?.GetValue<string>() ?? "";
static JsonArray Arr(IEnumerable<JsonNode?> xs) => new(xs.ToArray());

JsonObject MaterialEntry(TextureStore store, string materialPath)
{
    var roles = TextureStore.Classify(TextureStore.TextureParams(provider, materialPath));
    var o = new JsonObject { ["material"] = Path.GetFileName(Game.PackagePath(materialPath)) };
    if (TextureStore.ScalarParams(provider, materialPath).TryGetValue("TipPower", out var tipPower)) o["tipPower"] = tipPower;
    foreach (var (role, tex) in roles)
        if (store.Export(tex, png: role == "alpha", keepAlpha: role is "diffuse" or "orm") is { } rel)
        {
            o[role] = rel;
            if (role == "diffuse" && store.WithAlpha.Contains(rel)) o["diffuseAlpha"] = true;   // cut-out lives in the diffuse alpha
        }
    return o;
}

// UE FTransform (as dumped JSON) -> row-vector matrix S * R * T. Missing parts fall back to `fallback`.
static Matrix4x4 TransformMatrix(JsonNode? t, Matrix4x4? fallbackTranslation = null)
{
    var r = t?["Rotation"]; var tr = t?["Translation"]; var s = t?["Scale3D"];
    float F(JsonNode? n, string k, float d) => n?[k]?.GetValue<float>() ?? d;
    var scale = Matrix4x4.CreateScale(F(s, "X", 1), F(s, "Y", 1), F(s, "Z", 1));
    var rot = Matrix4x4.CreateFromQuaternion(new Quaternion(F(r, "X", 0), F(r, "Y", 0), F(r, "Z", 0), F(r, "W", 1)));
    var trans = tr != null ? Matrix4x4.CreateTranslation(F(tr, "X", 0), F(tr, "Y", 0), F(tr, "Z", 0)) : fallbackTranslation ?? Matrix4x4.Identity;
    return scale * rot * trans;
}

// FRotator (degrees) -> quaternion, UE convention
static Quaternion RotatorQuat(float pitch, float yaw, float roll)
{
    float d = MathF.PI / 360f;
    float sp = MathF.Sin(pitch * d), cp = MathF.Cos(pitch * d), sy = MathF.Sin(yaw * d), cy = MathF.Cos(yaw * d), sr = MathF.Sin(roll * d), cr = MathF.Cos(roll * d);
    return new Quaternion(cr * sp * sy - sr * cp * cy, -cr * sp * cy - sr * cp * sy, cr * cp * sy - sr * sp * cy, cr * cp * cy + sr * sp * sy);
}

// Pupil edge and iris rim radius (UV units, centre 0.5) of an iris texture, from its radial brightness profile.
static (float Pupil, float Rim) IrisRadii(string file)
{
    using var img = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.L8>(file);
    float Lum(float r)
    {
        float s = 0; int n = 0;
        for (int a = 0; a < 360; a += 15)
        {
            int x = (int)((img.Width - 1) * (0.5f + MathF.Cos(a * MathF.PI / 180) * r));
            int y = (int)((img.Height - 1) * (0.5f + MathF.Sin(a * MathF.PI / 180) * r));
            s += img[x, y].PackedValue; n++;
        }
        return s / n;
    }
    var prof = Enumerable.Range(0, 64).Select(i => (R: i / 128f, L: Lum(i / 128f))).ToArray();
    float dark = prof[0].L, iris = prof.Where(p => p.R > 0.3f && p.R < 0.45f).Max(p => p.L);
    float pupil = prof.FirstOrDefault(p => p.L > dark + 0.5f * (iris - dark)).R;
    float rim = prof.LastOrDefault(p => p.L > dark + 0.3f * (iris - dark)).R;
    return (pupil > 0 ? pupil : 0.24f, rim > 0.3f ? rim : 0.49f);
}

static Vector3 Centroid(float[] p)
{
    var c = Vector3.Zero; int n = p.Length / 3;
    for (int i = 0; i < p.Length; i += 3) c += new Vector3(p[i], p[i + 1], p[i + 2]);
    return n > 0 ? c / n : c;
}

int ExportAll(string outDir)
{
    Directory.CreateDirectory(outDir);
    // generated output only: start clean so renamed/removed files don't linger
    foreach (var sub in new[] { "tex", "hair", "clothes" })
        if (Directory.Exists(Path.Combine(outDir, sub))) Directory.Delete(Path.Combine(outDir, sub), true);
    var store = new TextureStore(provider, outDir, 2048);
    var catalog = new JsonObject { ["version"] = 1 };

    // body mesh + its own material textures
    var bodyFile = Path.GetFileName(Game.PackagePath(BodyMesh)) + ".glb";
    var bodyMorphs = WriteBody(BodyMesh, Path.Combine(outDir, bodyFile), false);
    catalog["body"] = bodyFile;
    catalog["skin"] = WritePoses(outDir);
    var bodyMats = new JsonObject();
    var bodyMatPaths = new Dictionary<string, string>();
    var bodyMesh = MeshExport.LoadSkeletal(provider, BodyMesh);
    using (var dto = MeshExport.Extract(bodyMesh).Dto)
        foreach (var m in dto.Materials)
            if (m.SlotName is { } slot && !bodyMats.ContainsKey(slot) && m.Material?.ResolvedObject?.GetPathName() is { } mp)
            {
                bodyMats[slot] = MaterialEntry(store, mp);
                bodyMatPaths[slot] = mp;
            }
    catalog["bodyMaterials"] = bodyMats;
    Console.WriteLine($"body materials: {bodyMats.ToJsonString()}");

    // customization tables (same order the game indexes them by)
    var cc = Defaults(CustomizationBp);
    var parts = new (string Key, string Diff, string Nrm)[] { ("face", "FaceTextures", "FaceNormals"), ("torso", "TorsoTextures", "TorsoNormals"), ("arms", "ArmTextures", "ArmNormals"), ("legs", "LegTextures", "LegNormals") };
    int nSkins = parts.Min(p => cc[p.Diff]?.AsArray().Count ?? 0);
    var skins = new JsonArray();
    for (int i = 0; i < nSkins; i++)
    {
        var set = new JsonObject();
        foreach (var (key, diff, nrm) in parts)
            set[key] = new JsonObject { ["diffuse"] = store.Export(RefPath(cc[diff]![i])), ["normal"] = store.Export(RefPath(cc[nrm]?[i])) };
        skins.Add(set);
        Console.WriteLine($"skin set {i}: {set.ToJsonString()}");
    }
    catalog["skinSets"] = skins;
    if (cc["Skin tint"] is JsonObject tint) catalog["defaultSkinTint"] = Arr(new[] { tint["R"], tint["G"], tint["B"] }.Select(x => x?.DeepClone()));
    if (cc["Hair root color"] is JsonObject hr) catalog["defaultHairRoot"] = Arr(new[] { hr["R"], hr["G"], hr["B"] }.Select(x => x?.DeepClone()));
    if (cc["Hair tip color"] is JsonObject ht) catalog["defaultHairTip"] = Arr(new[] { ht["R"], ht["G"], ht["B"] }.Select(x => x?.DeepClone()));
    if (cc["Morph Names"] is JsonArray names)
    {
        var labels = new JsonObject();
        foreach (var kv in names) if (kv?["Key"]?.GetValue<string>() is { } k && !labels.ContainsKey(k)) labels[k] = kv["Value"]?.DeepClone();
        catalog["morphLabels"] = labels;
    }

    // Hairstyles, placed like the game does: the hair mesh is a separate component attached rigidly to the
    // body's "head" socket. Relative transform = the DataAsset's HairPosition; where it has no translation
    // (G2 packs) the component's default location from BP_MenuCharacter's Hair component applies.
    var bodyHead = MeshExport.BoneComponentSpace(bodyMesh, "head");
    var menuParts = JsonNode.Parse(JsonConvert.SerializeObject(provider.LoadPackage(Game.PackagePath("/Game/Blueprints/BP_MenuCharacter") + ".uasset").GetExports()))!.AsArray();
    JsonNode? MenuPart(string name) => menuParts.FirstOrDefault(e => e?["Name"]?.GetValue<string>() == name + "_GEN_VARIABLE")?["Properties"];
    var menuHair = MenuPart("Hair")!;
    var dl = menuHair["RelativeLocation"];
    var defaultHairLoc = Matrix4x4.CreateTranslation(dl?["X"]?.GetValue<float>() ?? 0, dl?["Y"]?.GetValue<float>() ?? 0, dl?["Z"]?.GetValue<float>() ?? 0);
    var dr = menuHair["RelativeRotation"];
    var defaultHairRot = RotatorQuat(dr?["Pitch"]?.GetValue<float>() ?? 0, dr?["Yaw"]?.GetValue<float>() ?? 0, dr?["Roll"]?.GetValue<float>() ?? 0);
    Console.WriteLine($"menu hair component default: loc {dl?.ToJsonString()} rot {defaultHairRot}");
    static bool IsPhysicsProxy(string slot) => slot.Contains("ApexProxy", StringComparison.OrdinalIgnoreCase);
    var hair = new JsonArray();
    var styles = cc["HairStyles"]?.AsArray() ?? [];
    for (int i = 0; i < styles.Count; i++)
    {
        var daPath = RefPath(styles[i]);
        var daName = Path.GetFileName(Game.PackagePath(daPath));
        var entry = new JsonObject { ["index"] = i, ["name"] = daName };
        try
        {
            var da = Defaults(daPath);
            var meshAsset = RefPath(da["Mesh"]);
            var mesh = MeshExport.LoadSkeletal(provider, meshAsset);
            var hp = da["HairPosition"];
            var rel = hp != null ? TransformMatrix(hp, defaultHairLoc) : Matrix4x4.CreateFromQuaternion(defaultHairRot) * defaultHairLoc;
            var ex = MeshExport.Extract(mesh, rel * bodyHead, IsPhysicsProxy);
            // diagnostic: how far this moves the hair compared with the old head-bone-matching placement
            Matrix4x4.Invert(MeshExport.BoneComponentSpace(mesh, "head"), out var invHairHead);
            var oldEx = MeshExport.Extract(mesh, invHairHead * bodyHead, IsPhysicsProxy);
            var shift = (Centroid(ex.Mesh.Pos) - Centroid(oldEx.Mesh.Pos)) * 100;
            entry["shiftFromOldCm"] = $"{shift.X:F1} {shift.Y:F1} {shift.Z:F1}";
            oldEx.Dto.Dispose();
            var file = $"hair/{i:00}_{daName}.glb";
            Glb.Write(Path.Combine(outDir, file), daName, ex.Mesh);
            entry["file"] = file;
            // the placement baked into the vertices (UE space, rows): the editor needs it to apply a preset's hairTransform
            var place = rel * bodyHead;
            entry["place"] = Arr(new JsonNode?[] { place.M11, place.M12, place.M13, place.M21, place.M22, place.M23, place.M31, place.M32, place.M33, place.M41, place.M42, place.M43 });
            entry["mesh"] = Path.GetFileName(Game.PackagePath(meshAsset));
            var mats = new JsonObject();
            foreach (var m in ex.Dto.Materials)
                if (m.SlotName is { } slot && !IsPhysicsProxy(slot) && !mats.ContainsKey(slot) && m.Material?.ResolvedObject?.GetPathName() is { } mp)
                    mats[slot] = MaterialEntry(store, mp);
            entry["materials"] = mats;
            if (RefPath(da["Material"]) is { Length: > 0 } ov) entry["override"] = MaterialEntry(store, ov);
            ex.Dto.Dispose();
            Console.WriteLine($"hair {i:00} {daName}: {entry["mesh"]} {ex.Mesh.VertexCount} verts, {mats.Count} materials, moved {entry["shiftFromOldCm"]} cm (x y z, glTF)");
        }
        catch (Exception e) { entry["error"] = e.Message; Console.Error.WriteLine($"hair {i:00} {daName}: {e.GetType().Name} {e.Message}"); }
        hair.Add(entry);
    }
    catalog["hair"] = hair;

    // The clothes of the character-creation screen (its button shows or hides these two). They follow the body's bones and morphs.
    var clothes = new JsonArray();
    var bodyBones = bodyMesh.ReferenceSkeleton.FinalRefBoneInfo.Select(b => b.Name.Text).ToList();
    foreach (var part in new[] { "Torso", "Legs" })
    {
        var meshAsset = RefPath(MenuPart(part)?["SkeletalMesh"]);
        if (meshAsset.Length == 0) { Console.WriteLine($"clothes: nothing on {part}"); continue; }
        var mesh = MeshExport.LoadSkeletal(provider, meshAsset);
        var ex = MeshExport.Extract(mesh);
        var morphs = MeshExport.Morphs(mesh, ex.Mesh.VertexCount, bodyMorphs.Contains);
        var name = Path.GetFileName(Game.PackagePath(meshAsset));
        Glb.Write(Path.Combine(outDir, $"clothes/{name}.glb"), name, ex.Mesh, morphs);
        // same bones as the body's, perhaps in another order; one that the body lacks counts as its parent
        var bones = mesh.ReferenceSkeleton.FinalRefBoneInfo;
        float off = 0;
        int ToBody(int b)
        {
            int own = b, i;
            while ((i = bodyBones.FindIndex(n => string.Equals(n, bones[b].Name.Text, StringComparison.OrdinalIgnoreCase))) < 0) b = bones[b].ParentIndex;
            if (own == b) off = Math.Max(off, (MeshExport.BoneComponentSpace(mesh, bones[b].Name.Text).Translation - MeshExport.BoneComponentSpace(bodyMesh, bodyBones[i]).Translation).Length());
            return i;
        }
        var toBody = Enumerable.Range(0, bones.Length).Select(b => new Lazy<int>(() => ToBody(b))).ToArray();
        int n = Pose.WriteWeights(ex.Dto, Path.Combine(outDir, $"clothes/{name}_skin.bin"), b => toBody[b].Value);
        var mats = new JsonObject();
        foreach (var m in ex.Dto.Materials)
            if (m.SlotName is { } slot && !mats.ContainsKey(slot) && m.Material?.ResolvedObject?.GetPathName() is { } mp) mats[slot] = MaterialEntry(store, mp);
        ex.Dto.Dispose();
        clothes.Add(new JsonObject { ["name"] = name, ["file"] = $"clothes/{name}.glb", ["skin"] = $"clothes/{name}_skin.bin", ["vertices"] = n, ["materials"] = mats });
        Console.WriteLine($"clothes {name}: {n} verts, {morphs.Count} morphs, bones at most {off:F2} cm from the body's");
    }
    catalog["clothes"] = clothes;

    // pubic hair masks (pubicHairIndex), applied by the game through its tattoo layer; index 0 is "none"
    // names only (for the editor's index sliders): makeupMaskIndex -> MakeupMasks
    JsonArray Names(string prop) => Arr((cc[prop]?.AsArray() ?? []).Select(m => (JsonNode?)Path.GetFileName(Game.PackagePath(RefPath(m)))));
    // eyeColorIndex: the texture of both whole eyes
    catalog["eyeTextures"] = Arr((cc["EyeTexture"]?.AsArray() ?? []).Select(t => (JsonNode?)store.Export(RefPath(t))));
    catalog["eyeColors"] = Names("EyeColor");
    catalog["makeupMasks"] = Names("MakeupMasks");
    // eyeColors / eyeIris (not used by the editor): each EyeColor material's iris texture (a full iris disc, pupil to rim)
    // An empty override (MI_Female_Eye_Brown) means the eye master's (M_EyeRefractive) default iris.
    const string DefaultIris = "/Game/_Game/Materials/HumanSKin/MaterialLibrary/EpicEyes/Textures/T_Iris001_01_D";
    catalog["eyeIris"] = Arr((cc["EyeColor"]?.AsArray() ?? []).Select(m =>
    {
        if (!TextureStore.TextureParams(provider, RefPath(m)).TryGetValue("IrisBaseColor", out var iris)) return null;
        var rel = store.Export(iris.Length > 0 ? iris : DefaultIris);
        if (rel == null) return null;
        var (pupil, rim) = IrisRadii(Path.Combine(outDir, rel));   // pupil sizes differ between iris textures
        return (JsonNode?)new JsonObject { ["tex"] = rel, ["pupil"] = pupil, ["rim"] = rim };
    }));
    // makeup masks in face UV space; index 0 ("noMakeup") is none
    catalog["makeupMaskTex"] = Arr((cc["MakeupMasks"]?.AsArray() ?? []).Select((m, i) =>
        i == 0 ? null : (JsonNode?)store.Export(RefPath(m), png: true)));
    // lipstick: the face material's fixed lips mask
    foreach (var (slot, mp) in bodyMatPaths)
        if (bodyMats[slot] is JsonObject entry && TextureStore.TextureParams(provider, mp).TryGetValue("Lips Mask", out var lips))
            entry["lips"] = store.Export(lips, png: true);
    catalog["pubicMasks"] = Arr((cc["PubicHairMasks"]?.AsArray() ?? []).Select(m =>
    {
        var p = RefPath(m);
        return (JsonNode?)(p.StartsWith("/Engine/") ? null : store.Export(p, png: true));
    }));
    if (cc["PubicHairColor"] is JsonObject pc) catalog["defaultPubicColor"] = Arr(new[] { pc["R"], pc["G"], pc["B"] }.Select(x => x?.DeepClone()));

    // tattoos: name -> texture, from the game instance's table (only the alpha channel is used, as the mask)
    var tattoos = new JsonObject();
    foreach (var t in Defaults("/Game/EasySurvivalRPG/Blueprints/Game/GameInstance/BP_GameInstance")["Static Project Tattoos"]?.AsArray() ?? [])
        if (t?["Key"]?.GetValue<string>() is { } key && store.Export(RefPath(t["Value"]), png: true) is { } file) tattoos[key] = file;
    catalog["tattoos"] = tattoos;
    // eyes: where eyeEmissiveColor * eyeEmissiveStrength glows
    foreach (var (slot, mp) in bodyMatPaths)
        if (bodyMats[slot] is JsonObject entry && TextureStore.TextureParams(provider, mp).TryGetValue("EmissiveMask", out var glow))
            entry["glowMask"] = store.Export(glow, png: true);
    // colour-grading LUT of the character-creation screen (post-process volume of /Game/Levels/MainMenu2)
    catalog["menuLut"] = store.Export("/Game/CustomAssets/LUT/T_LUT_Filmic2_Menu", png: true);

    // the editor compares this with the installed game, to tell when the export is older
    if (Game.Build is { } build) catalog["gameBuild"] = build;

    File.WriteAllText(Path.Combine(outDir, "catalog.json"), catalog.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    long total = Directory.GetFiles(outDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
    Console.WriteLine($"wrote {outDir}/catalog.json; models folder is {total / 1048576.0:F0} MB");
    return 0;
}
