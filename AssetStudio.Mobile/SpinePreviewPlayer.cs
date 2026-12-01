using Microsoft.Maui.Graphics;
using Microsoft.Maui.Graphics.Platform;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System.Diagnostics;
using Spine40 = AssetStudioMobile.Spine40;
using Spine41 = AssetStudioMobile.Spine41;

namespace AssetStudioMobile;

/// <summary>
/// Small CPU-side Spine preview for the mobile app. It evaluates Spine poses
/// with the matching runtime and draws atlas-backed region and mesh
/// attachments. Meshes are rasterized triangle-by-triangle with their Spine
/// world vertices and atlas UVs; clipping attachments are not implemented.
/// </summary>
internal sealed class SpinePreviewPlayer : IDrawable, IDisposable
{
    private readonly ISpinePose _pose;
    private readonly Dictionary<string, byte[]> _regionPngs;
    private readonly byte[] _atlasPng;
    private readonly Dictionary<string, Microsoft.Maui.Graphics.IImage> _regions = new(StringComparer.Ordinal);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Microsoft.Maui.Graphics.IImage? _atlasImage;
    private bool _disposed;

    public Live2DModel.SkeletonInfo SkeletonInfo => _pose.Info;

    private SpinePreviewPlayer(ISpinePose pose, Dictionary<string, byte[]> regions, byte[] atlasPng)
    {
        _pose = pose;
        _regionPngs = regions;
        _atlasPng = atlasPng;
    }

    public static SpinePreviewPlayer Load(
        byte[] skeletonBytes,
        string atlasText,
        byte[] texturePng)
    {
        ArgumentNullException.ThrowIfNull(skeletonBytes);
        ArgumentNullException.ThrowIfNull(atlasText);
        ArgumentNullException.ThrowIfNull(texturePng);

        var pose = CreatePose(skeletonBytes, atlasText);
        try
        {
            if (pose.Info.BoneCount == 0)
                throw new InvalidDataException(
                    "The selected skeleton parsed with 0 bones. The selected TextAsset is not the model's Spine skeleton.");
            var atlas = Live2DModel.ParseAtlas(atlasText);
            var regions = LoadAtlasRegions(texturePng, atlas);
            if (regions.Count == 0)
                throw new InvalidDataException(
                    $"Atlas '{atlas.PageName}' has {atlas.Regions.Count} regions ({atlas.PageWidth}×{atlas.PageHeight} page), " +
                    $"but none fit the selected PNG ({GetImageSize(texturePng)}). Select the PNG packed with this atlas.");
            return new SpinePreviewPlayer(pose, regions, texturePng);
        }
        catch
        {
            pose.Dispose();
            throw;
        }
    }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        if (_disposed || dirtyRect.Width <= 0 || dirtyRect.Height <= 0)
            return;

        var parts = _pose.Evaluate((float)_clock.Elapsed.TotalSeconds);
        if (parts.Count == 0)
            return;

        var minX = parts.Min(part => part.MinX);
        var maxX = parts.Max(part => part.MaxX);
        var minY = parts.Min(part => part.MinY);
        var maxY = parts.Max(part => part.MaxY);
        var worldWidth = Math.Max(maxX - minX, 1f);
        var worldHeight = Math.Max(maxY - minY, 1f);
        var scale = Math.Min((dirtyRect.Width - 24f) / worldWidth, (dirtyRect.Height - 24f) / worldHeight);
        if (!float.IsFinite(scale) || scale <= 0)
            return;

        var centerX = (minX + maxX) * 0.5f;
        var centerY = (minY + maxY) * 0.5f;
        var screenCenterX = dirtyRect.Center.X;
        var screenCenterY = dirtyRect.Center.Y;

        foreach (var part in parts)
        {
            if (part.MeshVertices != null && part.MeshUvs != null && part.MeshTriangles != null)
            {
                DrawMesh(canvas, part, screenCenterX, screenCenterY, centerX, centerY, scale);
                continue;
            }

            if (!_regionPngs.TryGetValue(part.RegionName, out var png))
                continue;
            if (!_regions.TryGetValue(part.RegionName, out var image))
            {
                using var stream = new MemoryStream(png, writable: false);
                image = PlatformImage.FromStream(stream);
                _regions[part.RegionName] = image;
            }

            var width = Math.Max(part.Width * scale, 0.1f);
            var height = Math.Max(part.Height * scale, 0.1f);
            var x = screenCenterX + (part.CenterX - centerX) * scale;
            var y = screenCenterY - (part.CenterY - centerY) * scale;
            canvas.SaveState();
            canvas.Translate(x, y);
            canvas.Rotate(part.RotationDegrees);
            canvas.Alpha = Math.Clamp(part.Alpha, 0f, 1f);
            canvas.DrawImage(image, -width * 0.5f, -height * 0.5f, width, height);
            canvas.RestoreState();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _pose.Dispose();
        _atlasImage?.Dispose();
        _atlasImage = null;
        foreach (var image in _regions.Values)
            image.Dispose();
        _regions.Clear();
        _regionPngs.Clear();
    }

    private void DrawMesh(
        ICanvas canvas,
        SpinePartPose part,
        float screenCenterX,
        float screenCenterY,
        float worldCenterX,
        float worldCenterY,
        float scale)
    {
        var vertices = part.MeshVertices!;
        var uvs = part.MeshUvs!;
        var triangles = part.MeshTriangles!;
        if (vertices.Length < 6 || uvs.Length < vertices.Length || triangles.Length < 3)
            return;

        if (_atlasImage == null)
        {
            using var stream = new MemoryStream(_atlasPng, writable: false);
            _atlasImage = PlatformImage.FromStream(stream);
        }

        var textureWidth = _atlasImage.Width;
        var textureHeight = _atlasImage.Height;
        if (textureWidth <= 0 || textureHeight <= 0)
            return;

        canvas.Alpha = Math.Clamp(part.Alpha, 0f, 1f);
        for (var i = 0; i + 2 < triangles.Length; i += 3)
        {
            var a = triangles[i];
            var b = triangles[i + 1];
            var c = triangles[i + 2];
            var vertexCount = vertices.Length / 2;
            if ((uint)a >= vertexCount || (uint)b >= vertexCount || (uint)c >= vertexCount)
                continue;

            var uvA = a * 2;
            var uvB = b * 2;
            var uvC = c * 2;
            var sourceAx = uvs[uvA] * textureWidth;
            var sourceAy = uvs[uvA + 1] * textureHeight;
            var sourceBx = uvs[uvB] * textureWidth;
            var sourceBy = uvs[uvB + 1] * textureHeight;
            var sourceCx = uvs[uvC] * textureWidth;
            var sourceCy = uvs[uvC + 1] * textureHeight;

            var destAx = screenCenterX + (vertices[uvA] - worldCenterX) * scale;
            var destAy = screenCenterY - (vertices[uvA + 1] - worldCenterY) * scale;
            var destBx = screenCenterX + (vertices[uvB] - worldCenterX) * scale;
            var destBy = screenCenterY - (vertices[uvB + 1] - worldCenterY) * scale;
            var destCx = screenCenterX + (vertices[uvC] - worldCenterX) * scale;
            var destCy = screenCenterY - (vertices[uvC + 1] - worldCenterY) * scale;

            if (!TryCreateTextureTransform(
                    sourceAx, sourceAy, sourceBx, sourceBy, sourceCx, sourceCy,
                    destAx, destAy, destBx, destBy, destCx, destCy,
                    out var transform))
                continue;

            var clip = new PathF();
            clip.MoveTo(destAx, destAy);
            clip.LineTo(destBx, destBy);
            clip.LineTo(destCx, destCy);
            clip.Close();

            canvas.SaveState();
            canvas.ClipPath(clip);
            canvas.ConcatenateTransform(transform);
            canvas.DrawImage(_atlasImage, 0, 0, textureWidth, textureHeight);
            canvas.RestoreState();
        }
    }

    private static bool TryCreateTextureTransform(
        float sx0, float sy0, float sx1, float sy1, float sx2, float sy2,
        float dx0, float dy0, float dx1, float dy1, float dx2, float dy2,
        out System.Numerics.Matrix3x2 transform)
    {
        var sourceDx1 = sx1 - sx0;
        var sourceDy1 = sy1 - sy0;
        var sourceDx2 = sx2 - sx0;
        var sourceDy2 = sy2 - sy0;
        var determinant = sourceDx1 * sourceDy2 - sourceDx2 * sourceDy1;
        if (!float.IsFinite(determinant) || MathF.Abs(determinant) < 0.0001f)
        {
            transform = default;
            return false;
        }

        var inverse = 1f / determinant;
        var destDx1 = dx1 - dx0;
        var destDy1 = dy1 - dy0;
        var destDx2 = dx2 - dx0;
        var destDy2 = dy2 - dy0;
        var m11 = (destDx1 * sourceDy2 - destDx2 * sourceDy1) * inverse;
        var m21 = (sourceDx1 * destDx2 - sourceDx2 * destDx1) * inverse;
        var m12 = (destDy1 * sourceDy2 - destDy2 * sourceDy1) * inverse;
        var m22 = (sourceDx1 * destDy2 - sourceDx2 * destDy1) * inverse;
        var m31 = dx0 - sx0 * m11 - sy0 * m21;
        var m32 = dy0 - sx0 * m12 - sy0 * m22;
        transform = new System.Numerics.Matrix3x2(m11, m12, m21, m22, m31, m32);
        return float.IsFinite(m11) && float.IsFinite(m12) && float.IsFinite(m21)
            && float.IsFinite(m22) && float.IsFinite(m31) && float.IsFinite(m32);
    }

    private static ISpinePose CreatePose(byte[] bytes, string atlasText)
    {
        if (bytes.Length == 0)
            throw new InvalidDataException("The selected skeleton asset is empty.");

        var first = Array.Find(bytes, value => !char.IsWhiteSpace((char)value) && value != 0);
        if (first == (byte)'{' || first == (byte)'[')
        {
            var json = System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF', '\0', ' ', '\t', '\r', '\n');
            var version = Newtonsoft.Json.Linq.JObject.Parse(json)["skeleton"]?["spine"]?.ToString() ?? string.Empty;
            if (version.StartsWith("4.0", StringComparison.Ordinal))
                return Spine40Pose.FromJson(json, atlasText);
            if (version.StartsWith("4.1", StringComparison.Ordinal))
                return Spine41Pose.FromJson(json, atlasText);
            throw new NotSupportedException($"Unsupported Spine JSON version '{version}'. This preview supports 4.0 and 4.1.");
        }

        using var stream41 = new MemoryStream(bytes, writable: false);
        string version41;
        try { version41 = Spine41.SkeletonBinary.GetVersionString(stream41); }
        catch { version41 = string.Empty; }
        if (version41.StartsWith("4.1", StringComparison.Ordinal))
            return Spine41Pose.FromBinary(bytes, atlasText);

        using var stream40 = new MemoryStream(bytes, writable: false);
        string version40;
        try { version40 = Spine40.SkeletonBinary.GetVersionString(stream40); }
        catch { version40 = string.Empty; }
        if (version40.StartsWith("4.0", StringComparison.Ordinal))
            return Spine40Pose.FromBinary(bytes, atlasText);

        throw new NotSupportedException(
            $"Could not identify a supported Spine binary skeleton (detected '{version41}' / '{version40}'). " +
            "Select the actual .skel TextAsset together with its matching atlas and texture.");
    }

    private static Dictionary<string, byte[]> LoadAtlasRegions(
        byte[] texturePng,
        Live2DModel.AtlasInfo atlas)
    {
        using var texture = SixLabors.ImageSharp.Image.Load<Rgba32>(texturePng);
        // Some bundled NIKKE atlases omit page-level size metadata. Region
        // coordinates can still reveal that the logical atlas page was larger
        // than the selected (possibly downscaled) texture.
        var pageWidth = atlas.PageWidth > 0
            ? atlas.PageWidth
            : InferPageDimension(atlas.Regions, texture.Width, horizontal: true);
        var pageHeight = atlas.PageHeight > 0
            ? atlas.PageHeight
            : InferPageDimension(atlas.Regions, texture.Height, horizontal: false);
        var scaleX = texture.Width / (float)pageWidth;
        var scaleY = texture.Height / (float)pageHeight;

        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var region in atlas.Regions)
        {
            var x = (int)MathF.Round(region.X * scaleX);
            var y = (int)MathF.Round(region.Y * scaleY);
            var width = (int)MathF.Round(region.Width * scaleX);
            var height = (int)MathF.Round(region.Height * scaleY);

            x = Math.Clamp(x, 0, texture.Width);
            y = Math.Clamp(y, 0, texture.Height);
            width = Math.Clamp(width, 0, texture.Width - x);
            height = Math.Clamp(height, 0, texture.Height - y);
            if (width <= 0 || height <= 0)
                continue;

            using var crop = texture.Clone(context =>
                context.Crop(new SixLabors.ImageSharp.Rectangle(x, y, width, height)));
            if (region.Rotated)
                crop.Mutate(context => context.Rotate(270));
            using var encoded = new MemoryStream();
            crop.SaveAsPng(encoded);
            result[region.Name] = encoded.ToArray();
        }

        return result;
    }

    private static int InferPageDimension(
        IReadOnlyList<Live2DModel.AtlasRegion> regions,
        int textureDimension,
        bool horizontal)
    {
        long largestExtent = textureDimension;
        foreach (var region in regions)
        {
            var packedWidth = region.Rotated ? region.Height : region.Width;
            var packedHeight = region.Rotated ? region.Width : region.Height;
            var extent = horizontal ? (long)region.X + packedWidth : (long)region.Y + packedHeight;
            largestExtent = Math.Max(largestExtent, extent);
        }

        if (largestExtent >= 1L << 30)
            return (int)largestExtent;

        var page = 1;
        while (page < largestExtent)
            page <<= 1;
        return Math.Max(textureDimension, page);
    }

    private static string GetImageSize(byte[] png)
    {
        using var image = SixLabors.ImageSharp.Image.Load<Rgba32>(png);
        return $"{image.Width}×{image.Height}";
    }

    private interface ISpinePose : IDisposable
    {
        Live2DModel.SkeletonInfo Info { get; }
        IReadOnlyList<SpinePartPose> Evaluate(float seconds);
    }

    private readonly record struct SpinePartPose(
        string RegionName,
        float CenterX,
        float CenterY,
        float Width,
        float Height,
        float RotationDegrees,
        float Alpha,
        float MinX,
        float MinY,
        float MaxX,
        float MaxY,
        float[]? MeshVertices = null,
        float[]? MeshUvs = null,
        int[]? MeshTriangles = null);

    private static SpinePartPose MakePose(
        string name, float[] vertices, float alpha, bool axisAligned = false)
    {
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
        for (var i = 0; i + 1 < vertices.Length; i += 2)
        {
            minX = Math.Min(minX, vertices[i]);
            minY = Math.Min(minY, vertices[i + 1]);
            maxX = Math.Max(maxX, vertices[i]);
            maxY = Math.Max(maxY, vertices[i + 1]);
        }

        var centerX = (minX + maxX) * 0.5f;
        var centerY = (minY + maxY) * 0.5f;
        var width = maxX - minX;
        var height = maxY - minY;
        var rotation = 0f;
        if (!axisAligned && vertices.Length >= 8)
        {
            // Spine's region attachment vertices are bottom-left, top-left,
            // top-right, bottom-right in world space.
            var dx = vertices[6] - vertices[0];
            var dy = vertices[7] - vertices[1];
            width = MathF.Sqrt(dx * dx + dy * dy);
            rotation = MathF.Atan2(-dy, dx) * 180f / MathF.PI;
            var verticalX = vertices[2] - vertices[0];
            var verticalY = vertices[3] - vertices[1];
            height = MathF.Sqrt(verticalX * verticalX + verticalY * verticalY);
        }

        return new SpinePartPose(name, centerX, centerY, width, height, rotation, alpha,
            minX, minY, maxX, maxY);
    }

    private sealed class Spine40Pose : ISpinePose
    {
        private readonly Spine40.Skeleton _skeleton;
        private readonly Spine40.Animation? _animation;
        private float _lastTime;
        public Live2DModel.SkeletonInfo Info { get; }

        private Spine40Pose(Spine40.SkeletonData data)
        {
            _skeleton = new Spine40.Skeleton(data);
            var skin = data.DefaultSkin ?? (data.Skins.Count > 0 ? data.Skins.Items[0] : null);
            if (skin != null) _skeleton.SetSkin(skin);
            _skeleton.SetToSetupPose();
            _animation = data.Animations.Count > 0 ? data.Animations.Items[0] : null;
            Info = Describe(data);
        }

        public static Spine40Pose FromBinary(byte[] bytes, string atlasText)
        {
            var atlas = new Spine40.Atlas(new StringReader(atlasText), string.Empty, new NoTextureLoader40());
            var loader = new Spine40.SkeletonBinary(new Spine40.AtlasAttachmentLoader(atlas));
            using var stream = new MemoryStream(bytes, writable: false);
            return new Spine40Pose(loader.ReadSkeletonData(stream));
        }

        public static Spine40Pose FromJson(string json, string atlasText)
        {
            var atlas = new Spine40.Atlas(new StringReader(atlasText), string.Empty, new NoTextureLoader40());
            var loader = new Spine40.SkeletonJson(new Spine40.AtlasAttachmentLoader(atlas));
            return new Spine40Pose(loader.ReadSkeletonData(new StringReader(json)));
        }

        public IReadOnlyList<SpinePartPose> Evaluate(float seconds)
        {
            _skeleton.SetToSetupPose();
            if (_animation != null)
                _animation.Apply(_skeleton, _lastTime, seconds, true, null, 1f, Spine40.MixBlend.Replace, Spine40.MixDirection.In);
            _lastTime = seconds;
            _skeleton.UpdateWorldTransform();

            var parts = new List<SpinePartPose>();
            var slots = _skeleton.DrawOrder;
            for (var index = 0; index < slots.Count; index++)
            {
                var slot = slots.Items[index];
                var attachment = slot.Attachment;
                if (attachment is Spine40.RegionAttachment region && region.RendererObject is Spine40.AtlasRegion regionInfo)
                {
                    var vertices = new float[8];
                    region.ComputeWorldVertices(slot.Bone, vertices, 0);
                    parts.Add(MakePose(regionInfo.name, vertices, slot.A * region.A));
                }
                else if (attachment is Spine40.MeshAttachment mesh && mesh.RendererObject is Spine40.AtlasRegion meshInfo)
                {
                    var count = mesh.WorldVerticesLength;
                    if (count <= 0 || count > 200_000)
                        continue;
                    var vertices = new float[count];
                    mesh.ComputeWorldVertices(slot, 0, count, vertices, 0, 2);
                    parts.Add(MakePose(meshInfo.name, vertices, slot.A * mesh.A, axisAligned: true) with
                    {
                        MeshVertices = vertices,
                        MeshUvs = mesh.UVs,
                        MeshTriangles = mesh.Triangles
                    });
                }
            }
            return parts;
        }

        public void Dispose() { }
        private static Live2DModel.SkeletonInfo Describe(Spine40.SkeletonData data) =>
            new("Spine 4.0", data.Bones.Count, data.Slots.Count, data.Animations.Count,
                string.Join(", ", data.Bones.Items.Take(Math.Min(data.Bones.Count, 12)).Select(item => item.Name)),
                string.Join(", ", data.Slots.Items.Take(Math.Min(data.Slots.Count, 12)).Select(item => item.Name)),
                string.Join(", ", data.Animations.Items.Take(Math.Min(data.Animations.Count, 12)).Select(item => item.Name)));
    }

    private sealed class Spine41Pose : ISpinePose
    {
        private readonly Spine41.Skeleton _skeleton;
        private readonly Spine41.Animation? _animation;
        private float _lastTime;
        public Live2DModel.SkeletonInfo Info { get; }

        private Spine41Pose(Spine41.SkeletonData data)
        {
            _skeleton = new Spine41.Skeleton(data);
            var skin = data.DefaultSkin ?? (data.Skins.Count > 0 ? data.Skins.Items[0] : null);
            if (skin != null) _skeleton.SetSkin(skin);
            _skeleton.SetToSetupPose();
            _animation = data.Animations.Count > 0 ? data.Animations.Items[0] : null;
            Info = Describe(data);
        }

        public static Spine41Pose FromBinary(byte[] bytes, string atlasText)
        {
            var atlas = new Spine41.Atlas(new StringReader(atlasText), string.Empty, new NoTextureLoader41());
            var loader = new Spine41.SkeletonBinary(new Spine41.AtlasAttachmentLoader(atlas));
            using var stream = new MemoryStream(bytes, writable: false);
            return new Spine41Pose(loader.ReadSkeletonData(stream));
        }

        public static Spine41Pose FromJson(string json, string atlasText)
        {
            var atlas = new Spine41.Atlas(new StringReader(atlasText), string.Empty, new NoTextureLoader41());
            var loader = new Spine41.SkeletonJson(new Spine41.AtlasAttachmentLoader(atlas));
            return new Spine41Pose(loader.ReadSkeletonData(new StringReader(json)));
        }

        public IReadOnlyList<SpinePartPose> Evaluate(float seconds)
        {
            _skeleton.SetToSetupPose();
            if (_animation != null)
                _animation.Apply(_skeleton, _lastTime, seconds, true, null, 1f, Spine41.MixBlend.Replace, Spine41.MixDirection.In);
            _lastTime = seconds;
            _skeleton.UpdateWorldTransform();

            var parts = new List<SpinePartPose>();
            var slots = _skeleton.DrawOrder;
            for (var index = 0; index < slots.Count; index++)
            {
                var slot = slots.Items[index];
                var attachment = slot.Attachment;
                if (attachment is Spine41.RegionAttachment region && region.Region is Spine41.AtlasRegion regionInfo)
                {
                    var vertices = new float[8];
                    region.ComputeWorldVertices(slot, vertices, 0);
                    parts.Add(MakePose(regionInfo.name, vertices, slot.A * region.A));
                }
                else if (attachment is Spine41.MeshAttachment mesh && mesh.Region is Spine41.AtlasRegion meshInfo)
                {
                    var count = mesh.WorldVerticesLength;
                    if (count <= 0 || count > 200_000)
                        continue;
                    var vertices = new float[count];
                    mesh.ComputeWorldVertices(slot, 0, count, vertices, 0, 2);
                    parts.Add(MakePose(meshInfo.name, vertices, slot.A * mesh.A, axisAligned: true) with
                    {
                        MeshVertices = vertices,
                        MeshUvs = mesh.UVs,
                        MeshTriangles = mesh.Triangles
                    });
                }
            }
            return parts;
        }

        public void Dispose() { }
        private static Live2DModel.SkeletonInfo Describe(Spine41.SkeletonData data) =>
            new("Spine 4.1", data.Bones.Count, data.Slots.Count, data.Animations.Count,
                string.Join(", ", data.Bones.Items.Take(Math.Min(data.Bones.Count, 12)).Select(item => item.Name)),
                string.Join(", ", data.Slots.Items.Take(Math.Min(data.Slots.Count, 12)).Select(item => item.Name)),
                string.Join(", ", data.Animations.Items.Take(Math.Min(data.Animations.Count, 12)).Select(item => item.Name)));
    }

    private sealed class NoTextureLoader40 : Spine40.TextureLoader
    {
        public void Load(Spine40.AtlasPage page, string path) => page.rendererObject = path;
        public void Unload(object texture) { }
    }

    private sealed class NoTextureLoader41 : Spine41.TextureLoader
    {
        public void Load(Spine41.AtlasPage page, string path) => page.rendererObject = path;
        public void Unload(object texture) { }
    }
}
