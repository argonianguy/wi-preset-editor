using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse_Conversion.Animations;

/// The character-creation screen's animation for the editor (no physics), as ABP_MenuChar plays it:
///   idle  = RandomPlayer over Female_Idle_Base1 / AFK6-10 (weighted by ChanceToPlay, 0.2 s blend-in)
///   blink = RandomPlayer over the Face/Blink* clips, applied as a mesh-space additive (curves drive Eye Blink L/R)
///   breath = looping Breath, applied as a second mesh-space additive (curve drives Ribcage Size)
/// Bone data is in glTF space: quaternion (x, y, z, w) and translation (m). Pose clips hold local transforms;
/// additive clips hold deltas: rotation dq (applied as meshRot' = dq * meshRot) and translation dt (added locally).
/// Needs CUE4Parse-Natives (ACL) next to the exporter for the ACL-compressed additive clips.
static class Anim
{
    public const string MenuAbp = "/Game/_Game/Models/Character/BaseFemale/UE5/ABP_MenuChar";
    /// Morphs driven by the clips' curves; always exported into the body GLB.
    public static readonly string[] CurveMorphs = ["Eye Blink Left", "Eye Blink Right", "Ribcage Size"];

    public record Entry(string Path, float Chance, float BlendIn);

    /// The anim blueprint's players: RandomPlayers of full poses (idles) or additive clips (blinks), and additive
    /// SequencePlayers (breath). The idle SequencePlayer (Base1 alone) is behind a bool that defaults to false.
    public static (List<Entry> Idles, List<Entry> Blinks, List<string> Loops) ReadBlueprint(DefaultFileProvider provider, JsonObject cdo)
    {
        var idles = new List<Entry>(); var blinks = new List<Entry>(); var loops = new List<string>();
        static string Clean(string p) => p.Contains('.') ? p[..p.LastIndexOf('.')] : p;
        bool Additive(string p) => Load(provider, p).AdditiveAnimType != EAdditiveAnimationType.AAT_None;
        foreach (var (key, node) in cdo)
        {
            if (key.StartsWith("AnimGraphNode_RandomPlayer") && node?["Entries"] is JsonArray entries)
            {
                var list = entries.Select(e => new Entry(Clean(e!["Sequence"]!["ObjectPath"]!.GetValue<string>()),
                    e["ChanceToPlay"]!.GetValue<float>(), e["BlendIn"]?["BlendTime"]?.GetValue<float>() ?? 0.2f)).ToList();
                (list.Count > 0 && Additive(list[0].Path) ? blinks : idles).AddRange(list);
            }
            else if (key.StartsWith("AnimGraphNode_SequencePlayer") && node?["Sequence"]?["ObjectPath"]?.GetValue<string>() is { } sp
                     && Additive(Clean(sp)))
                loops.Add(Clean(sp));
        }
        return (idles, blinks, loops);
    }

    static UAnimSequence Load(DefaultFileProvider provider, string asset)
    {
        var path = Game.PackagePath(asset);
        return provider.LoadPackageObject<UAnimSequence>(path + "." + Path.GetFileName(path));
    }

    /// Writes `<file>` (float32) and returns the catalog entry (skin.anim).
    public static JsonObject Write(DefaultFileProvider provider, USkeletalMesh mesh, string outDir, string file,
                                   List<Entry> idles, List<Entry> blinks, List<string> loops, float[]? checkIdleMatrices)
    {
        var info = mesh.ReferenceSkeleton.FinalRefBoneInfo;
        var refPose = mesh.ReferenceSkeleton.FinalRefBonePose;
        int nb = info.Length;
        var morphByNorm = MeshExport.MorphNames(mesh).GroupBy(MeshExport.Norm).ToDictionary(g => g.Key, g => g.First());
        foreach (var t in refPose)
            if (Math.Abs(t.Scale3D.X - 1) + Math.Abs(t.Scale3D.Y - 1) + Math.Abs(t.Scale3D.Z - 1) > 1e-4)
            { Console.WriteLine("  warning: the reference pose has scaled bones (the editor ignores bone scale)"); break; }

        var restQ = refPose.Select(t => G(Q(t.Rotation))).ToArray();
        var restT = refPose.Select(t => G(V(t.Translation))).ToArray();
        var data = new List<float>();
        var clips = new JsonObject();
        var paths = idles.Select(e => e.Path).Concat(blinks.Select(e => e.Path)).Concat(loops).Distinct().ToList();
        foreach (var path in paths)
        {
            var seq = Load(provider, path);
            var name = Path.GetFileName(Game.PackagePath(path));
            var set = seq.ConvertAnims();
            var cs = set.Sequences[0];
            var skel = set.Skeleton.ReferenceSkeleton;
            var sb = skel.FinalRefBoneInfo; var sp = skel.FinalRefBonePose;
            int frames = Math.Max(1, cs.NumFrames), ns = sb.Length;
            float length = seq.SequenceLength;
            var kind = seq.AdditiveAnimType;

            // sample every skeleton bone at every frame (bones without keys: the skeleton's reference)
            var q = new Quaternion[frames, ns]; var p = new Vector3[frames, ns]; var has = new bool[ns];
            for (int j = 0; j < ns; j++) has[j] = j < cs.Tracks.Count && cs.Tracks[j].HasKeys();
            for (int f = 0; f < frames; f++)
                for (int j = 0; j < ns; j++)
                {
                    FQuat rq = sp[j].Rotation; FVector rp = sp[j].Translation, rs = sp[j].Scale3D;
                    if (has[j]) cs.Tracks[j].GetBoneTransform(f, frames, ref rq, ref rp, ref rs);
                    q[f, j] = Q(rq); p[f, j] = V(rp);
                }

            // additive clips: CUE4Parse returns them applied to the skeleton's reference pose; take the deltas back out
            // (unless this CUE4Parse build left them raw: then most rotations are identity rather than the reference)
            if (kind != EAdditiveAnimationType.AAT_None)
            {
                int nearRef = 0, nearId = 0;
                for (int j = 0; j < ns; j++)
                {
                    if (Math.Abs(Quaternion.Dot(q[0, j], Q(sp[j].Rotation))) > 0.99999f) nearRef++;
                    if (Math.Abs(q[0, j].W) > 0.99999f) nearId++;
                }
                bool raw = nearId > nearRef;
                if (!raw)
                {
                    var refMs = MeshRot(ns, j => Q(sp[j].Rotation), sb);
                    for (int f = 0; f < frames; f++)
                    {
                        int ff = f;
                        var ms = kind == EAdditiveAnimationType.AAT_RotationOffsetMeshSpace ? MeshRot(ns, j => q[ff, j], sb) : null;
                        for (int j = 0; j < ns; j++)
                        {
                            q[f, j] = ms != null ? Mul(ms[j], Inv(refMs[j])) : Mul(q[f, j], Inv(Q(sp[j].Rotation)));
                            p[f, j] -= V(sp[j].Translation);
                        }
                    }
                }
                Console.WriteLine($"  {name}: {kind}, {(raw ? "raw deltas" : "deltas recovered from the rebased clip")}");
            }

            var trackOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int j = 0; j < ns; j++) trackOf.TryAdd(sb[j].Name.Text, j);
            bool additive = kind != EAdditiveAnimationType.AAT_None;
            var tracks = new JsonArray();
            int nRot = 0, nPos = 0;
            for (int i = 0; i < nb; i++)
            {
                if (!trackOf.TryGetValue(info[i].Name.Text, out var j) || !has[j]) continue;
                var rq = new Quaternion[frames]; var rt = new Vector3[frames];
                for (int f = 0; f < frames; f++)
                {
                    rq[f] = G(q[f, j]); rt[f] = G(p[f, j]);
                    if (f > 0 && Quaternion.Dot(rq[f], rq[f - 1]) < 0) rq[f] = Neg(rq[f]);   // continuous for interpolation
                }
                var q0 = additive ? Quaternion.Identity : restQ[i]; var t0 = additive ? Vector3.Zero : restT[i];
                bool rotConst = rq.All(x => Math.Abs(Quaternion.Dot(x, rq[0])) > 0.999999f);
                bool rotRest = rotConst && Math.Abs(Quaternion.Dot(rq[0], q0)) > 0.999999f;
                bool posConst = rt.All(x => (x - rt[0]).Length() < 1e-5f);
                bool posRest = posConst && (rt[0] - t0).Length() < 1e-5f;
                if (rotRest && posRest) continue;
                int rotOff = data.Count, rotN = rotRest ? 0 : rotConst ? 1 : frames;
                for (int f = 0; f < rotN; f++) data.AddRange([rq[f].X, rq[f].Y, rq[f].Z, rq[f].W]);
                int posOff = data.Count, posN = posRest ? 0 : posConst ? 1 : frames;
                for (int f = 0; f < posN; f++) data.AddRange([rt[f].X, rt[f].Y, rt[f].Z]);
                if (rotN > 0) nRot++;
                if (posN > 0) nPos++;
                foreach (var v in new[] { i, rotOff, rotN, posOff, posN }) tracks.Add(v);
            }

            var curves = new JsonObject();
            foreach (var c in seq.CompressedCurveData?.FloatCurves ?? [])
            {
                var cname = c.CurveName.Text;
                if (!morphByNorm.TryGetValue(MeshExport.Norm(cname), out var morph))
                { Console.WriteLine($"  {name}: curve '{cname}' drives no morph, skipped"); continue; }
                if (!CurveMorphs.Contains(morph, StringComparer.OrdinalIgnoreCase))
                    Console.WriteLine($"  warning: {name} drives morph '{morph}', which isn't in Anim.CurveMorphs (not exported)");
                curves[morph] = data.Count;
                for (int f = 0; f < frames; f++) data.Add(c.FloatCurve.Eval(frames > 1 ? f * length / (frames - 1) : 0));
            }
            if (seq.CompressedCurveNames?.Length > 0 && curves.Count == 0 && seq.CompressedCurveData?.FloatCurves == null)
                Console.WriteLine($"  warning: {name}: its curves couldn't be decoded");

            clips[name] = new JsonObject
            {
                ["length"] = length, ["frames"] = frames, ["additive"] = additive,
                ["tracks"] = tracks, ["curves"] = curves,
            };
            Console.WriteLine($"  clip {name}: {frames} frames, {length:F2} s, {nRot} rotation / {nPos} translation tracks, curves: {string.Join(", ", curves.Select(c => c.Key))}");

            if (checkIdleMatrices != null && !additive && name == "Female_Idle_Base1") CheckFrame0(info, restQ, restT, data, tracks, checkIdleMatrices);
        }

        var floats = data.ToArray();
        File.WriteAllBytes(Path.Combine(outDir, file), MemoryMarshal.AsBytes(floats.AsSpan()).ToArray());
        string Short(string p) => Path.GetFileName(Game.PackagePath(p));
        JsonArray List(List<Entry> es) => new(es.Select(e => (JsonNode)new JsonObject { ["clip"] = Short(e.Path), ["chance"] = e.Chance, ["blend"] = e.BlendIn }).ToArray());
        return new JsonObject
        {
            ["file"] = file,
            ["parents"] = new JsonArray(info.Select(b => JsonValue.Create(b.ParentIndex)).ToArray<JsonNode?>()),
            ["rest"] = new JsonArray(Enumerable.Range(0, nb).SelectMany(i => new[] { restQ[i].X, restQ[i].Y, restQ[i].Z, restQ[i].W, restT[i].X, restT[i].Y, restT[i].Z })
                .Select(v => JsonValue.Create(MathF.Round(v, 6))).ToArray<JsonNode?>()),
            ["clips"] = clips,
            ["idle"] = List(idles),
            ["blink"] = List(blinks),
            ["loop"] = new JsonArray(loops.Select(l => JsonValue.Create(Short(l))).ToArray<JsonNode?>()),
        };
    }

    /// Frame 0 of the base idle through glTF-space FK (as the editor does it) vs the static pose's matrices.
    static void CheckFrame0(FMeshBoneInfo[] info, Quaternion[] restQ, Vector3[] restT, List<float> data, JsonArray tracks, float[] expected)
    {
        int nb = info.Length;
        var lq = (Quaternion[])restQ.Clone(); var lt = (Vector3[])restT.Clone();
        for (int k = 0; k < tracks.Count; k += 5)
        {
            int i = (int)tracks[k]!, ro = (int)tracks[k + 1]!, rn = (int)tracks[k + 2]!, po = (int)tracks[k + 3]!, pn = (int)tracks[k + 4]!;
            if (rn > 0) lq[i] = new Quaternion(data[ro], data[ro + 1], data[ro + 2], data[ro + 3]);
            if (pn > 0) lt[i] = new Vector3(data[po], data[po + 1], data[po + 2]);
        }
        var (R, P) = Fk(info, lq, lt);
        var (Rb, Pb) = Fk(info, restQ, restT);
        double worst = 0;
        for (int i = 0; i < nb; i++)
        {
            var qc = Mul(R[i], Inv(Rb[i]));
            var m = Matrix4x4.CreateFromQuaternion(qc);          // row-vector: rows are the images of the axes
            var t = P[i] - Vector3.Transform(Pb[i], qc);
            float[] mine = [m.M11, m.M21, m.M31, t.X, m.M12, m.M22, m.M32, t.Y, m.M13, m.M23, m.M33, t.Z];
            for (int c = 0; c < 12; c++) worst = Math.Max(worst, Math.Abs(mine[c] - expected[i * 12 + c]));
        }
        Console.WriteLine($"  check: frame 0 via glTF FK vs the static pose matrices, max difference {worst:G3}");
    }

    static (Quaternion[] R, Vector3[] P) Fk(FMeshBoneInfo[] info, Quaternion[] lq, Vector3[] lt)
    {
        var R = new Quaternion[info.Length]; var P = new Vector3[info.Length];
        for (int i = 0; i < info.Length; i++)
        {
            int pa = info[i].ParentIndex;
            if (pa < 0) { R[i] = lq[i]; P[i] = lt[i]; }
            else { R[i] = Mul(R[pa], lq[i]); P[i] = P[pa] + Vector3.Transform(lt[i], R[pa]); }
        }
        return (R, P);
    }

    static Quaternion[] MeshRot(int n, Func<int, Quaternion> local, FMeshBoneInfo[] bones)
    {
        var ms = new Quaternion[n];
        for (int j = 0; j < n; j++) ms[j] = bones[j].ParentIndex >= 0 ? Mul(ms[bones[j].ParentIndex], local(j)) : local(j);
        return ms;
    }

    static Quaternion Q(FQuat q) => Quaternion.Normalize(new Quaternion(q.X, q.Y, q.Z, q.W));
    static Vector3 V(FVector v) => new(v.X, v.Y, v.Z);
    /// UE -> glTF: the axis swap (x, y, z) -> (x, z, y) is a reflection, so a rotation's axis maps and its angle flips.
    static Quaternion G(Quaternion q) => new(-q.X, -q.Z, -q.Y, q.W);
    static Vector3 G(Vector3 t) => new Vector3(t.X, t.Z, t.Y) * 0.01f;
    static Quaternion Neg(Quaternion q) => new(-q.X, -q.Y, -q.Z, -q.W);
    static Quaternion Inv(Quaternion q) => new(-q.X, -q.Y, -q.Z, q.W);
    /// Hamilton product (a * b = rotate by b, then by a), as UE's FQuat.
    static Quaternion Mul(Quaternion a, Quaternion b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);
}
