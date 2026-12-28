using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse_Conversion.Animations;
using CUE4Parse_Conversion.Dto;

/// Poses for the editor, without changing the body GLB (it stays a plain mesh that any tool can import):
/// a skin file (per vertex up to MaxInfluences bone indices + weights) and, per pose, one skinning matrix per bone
/// (posed component space * inverse bind component space), converted to glTF space. The editor blends the morphs in
/// bind space, as the game does, then skins: p' = sum_b w_b * M_b * p. The bind pose is the A-pose (no matrices).
static class Pose
{
    public const int MaxInfluences = 8;

    /// "idle": the character-creation screen's standing pose. BP_MenuCharacter's anim blueprint ABP_MenuChar plays
    /// Female_Idle_Base1 (random AFK idles, blinks and breathing on top).
    public static readonly (string Key, string Label, string Anim, float Time)[] GamePoses =
        [("idle", "Game (customization)", "/Game/_Game/Animations/Idle/Female_Idle_Base1", 0f)];

    /// Writes `<skinFile>` and returns the catalog entry.
    public static JsonObject Write(DefaultFileProvider provider, USkeletalMesh mesh, SkeletalMeshDto dto, string outDir, string skinFile,
                                   IReadOnlyList<(string Key, string Label, string Anim, float Time)> poses)
    {
        var info = mesh.ReferenceSkeleton.FinalRefBoneInfo;
        var refPose = mesh.ReferenceSkeleton.FinalRefBonePose;
        int nb = info.Length;

        int vertices = WriteWeights(dto, Path.Combine(outDir, skinFile), b => b);

        var bind = ComponentSpace(info, i => Local(refPose[i].Rotation, refPose[i].Translation, refPose[i].Scale3D));
        var posesJson = new JsonObject();
        foreach (var (key, label, animPath, time) in poses)
        {
            var path = Game.PackagePath(animPath);
            var seq = provider.LoadPackageObject<UAnimSequence>(path + "." + Path.GetFileName(path));
            var set = seq.ConvertAnims();
            var cs = set.Sequences[0];
            var skelBones = set.Skeleton.ReferenceSkeleton.FinalRefBoneInfo;
            var trackOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int j = 0; j < skelBones.Length; j++) trackOf.TryAdd(skelBones[j].Name.Text, j);
            float frame = Math.Clamp(time * cs.FramesPerSecond, 0, Math.Max(0, cs.NumFrames - 1));
            int animated = 0;
            var posed = ComponentSpace(info, i =>
            {
                FQuat q = refPose[i].Rotation; FVector p = refPose[i].Translation, s = refPose[i].Scale3D;
                if (trackOf.TryGetValue(info[i].Name.Text, out var j) && j < cs.Tracks.Count && cs.Tracks[j].HasKeys())
                {
                    cs.Tracks[j].GetBoneTransform(frame, cs.NumFrames, ref q, ref p, ref s);
                    animated++;
                }
                return Local(q, p, s);
            });
            var m = new JsonArray();
            for (int i = 0; i < nb; i++)
            {
                Matrix4x4.Invert(bind[i], out var inv);
                foreach (var v in ToGltf(inv * posed[i])) m.Add(v);
            }
            posesJson[key] = new JsonObject { ["label"] = label, ["anim"] = Path.GetFileName(path), ["frame"] = frame, ["matrices"] = m };
            Console.WriteLine($"  pose {key}: {Path.GetFileName(path)} frame {frame}, {animated}/{nb} bones animated");
        }
        return new JsonObject
        {
            ["file"] = skinFile,
            ["influences"] = MaxInfluences,
            ["vertices"] = vertices,
            ["bones"] = new JsonArray(info.Select(b => JsonValue.Create(b.Name.Text)).ToArray<JsonNode?>()),
            ["poses"] = posesJson,
        };
    }

    /// Skin weights: the strongest MaxInfluences per vertex, renormalised. `bone` maps the mesh's bones to the body's.
    public static int WriteWeights(SkeletalMeshDto dto, string path, Func<int, int> bone)
    {
        var verts = dto.LODs[0].Vertices;
        var joints = new ushort[verts.Length * MaxInfluences];
        var weights = new float[verts.Length * MaxInfluences];
        for (int i = 0; i < verts.Length; i++)
        {
            var inf = (verts[i].Influences ?? []).Select(x => (Bone: (int)x.Bone, W: Convert.ToSingle(x.Weight)))
                .Where(x => x.W > 0).OrderByDescending(x => x.W).Take(MaxInfluences).ToArray();
            float sum = inf.Sum(x => x.W);
            for (int k = 0; k < inf.Length; k++)
            {
                joints[i * MaxInfluences + k] = (ushort)bone(inf[k].Bone);
                weights[i * MaxInfluences + k] = sum > 0 ? inf[k].W / sum : 0;
            }
        }
        using (var fs = File.Create(path))
        {
            fs.Write(MemoryMarshal.AsBytes(joints.AsSpan()));
            fs.Write(MemoryMarshal.AsBytes(weights.AsSpan()));
        }
        return verts.Length;
    }

    static Matrix4x4 Local(FQuat q, FVector p, FVector s) =>
        Matrix4x4.CreateScale(s.X, s.Y, s.Z) * Matrix4x4.CreateFromQuaternion(new Quaternion(q.X, q.Y, q.Z, q.W)) * Matrix4x4.CreateTranslation(p.X, p.Y, p.Z);

    /// Component-space matrices (UE row-vector convention: local * parent * ...). Parents come before children.
    static Matrix4x4[] ComponentSpace(FMeshBoneInfo[] info, Func<int, Matrix4x4> local)
    {
        var cs = new Matrix4x4[info.Length];
        for (int i = 0; i < info.Length; i++)
        {
            var l = local(i);
            int p = info[i].ParentIndex;
            cs[i] = p >= 0 ? l * cs[p] : l;
        }
        return cs;
    }

    /// A UE row-vector affine map (cm) -> 12 numbers of the same map in glTF space (m, Y up), row-major 3x4 for
    /// column vectors: x' = m0 x + m1 y + m2 z + m3, etc. glTF = C(UE) with C: (x, y, z) -> (x, z, y) / 100.
    static IEnumerable<JsonNode?> ToGltf(Matrix4x4 ue)
    {
        var C = new Matrix4x4(0.01f, 0, 0, 0, 0, 0, 0.01f, 0, 0, 0.01f, 0, 0, 0, 0, 0, 1);   // row-vector: p * C
        Matrix4x4.Invert(C, out var Ci);
        var g = Ci * ue * C;                                                                   // glTF -> UE -> map -> glTF
        float[,] a = { { g.M11, g.M12, g.M13, g.M14 }, { g.M21, g.M22, g.M23, g.M24 }, { g.M31, g.M32, g.M33, g.M34 }, { g.M41, g.M42, g.M43, g.M44 } };
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 4; c++)
                yield return JsonValue.Create(MathF.Round(a[c, r], 6));                         // transpose: row-vector -> column-vector
    }
}
