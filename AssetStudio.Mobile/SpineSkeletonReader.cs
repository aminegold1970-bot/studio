namespace AssetStudioMobile;

/// <summary>
/// Reads NIKKE's Spine binary skeletons with the matching Spine runtime version.
/// This supplies real skeleton/animation metadata to the mobile preview; it is
/// deliberately separate from rendering so runtime parsing failures are clear.
/// </summary>
internal static class SpineSkeletonReader
{
    public static Live2DModel.SkeletonInfo Describe(byte[] bytes, string atlasText)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length == 0)
            return Empty("No Spine skeleton bytes were supplied.");

        var firstByte = Array.Find(bytes, value => !char.IsWhiteSpace((char)value) && value != 0);
        if (firstByte == (byte)'{' || firstByte == (byte)'[')
            return Live2DModel.DescribeSkeleton(bytes);

        var version = ReadVersion(bytes);
        if (version.StartsWith("4.0", StringComparison.Ordinal))
            return Read40(bytes, atlasText);
        if (version.StartsWith("4.1", StringComparison.Ordinal))
            return Read41(bytes, atlasText);
        return Empty($"Unsupported Spine skeleton version: {version}. This viewer supports Spine 4.0 and 4.1.");
    }

    private static string ReadVersion(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        try
        {
            return AssetStudioMobile.Spine41.SkeletonBinary.GetVersionString(stream);
        }
        catch
        {
            stream.Position = 0;
            return AssetStudioMobile.Spine40.SkeletonBinary.GetVersionString(stream);
        }
    }

    private static Live2DModel.SkeletonInfo Read40(byte[] bytes, string atlasText)
    {
        var atlas = new AssetStudioMobile.Spine40.Atlas(
            new StringReader(atlasText), string.Empty, new NoTextureLoader40());
        var loader = new AssetStudioMobile.Spine40.SkeletonBinary(
            new AssetStudioMobile.Spine40.AtlasAttachmentLoader(atlas));
        using var stream = new MemoryStream(bytes, writable: false);
        var data = loader.ReadSkeletonData(stream);
        return CreateInfo(
            "Spine 4.0 binary skeleton",
            data.Bones.Select(bone => bone.Name),
            data.Slots.Select(slot => slot.Name),
            data.Animations.Select(animation => animation.Name));
    }

    private static Live2DModel.SkeletonInfo Read41(byte[] bytes, string atlasText)
    {
        var atlas = new AssetStudioMobile.Spine41.Atlas(
            new StringReader(atlasText), string.Empty, new NoTextureLoader41());
        var loader = new AssetStudioMobile.Spine41.SkeletonBinary(
            new AssetStudioMobile.Spine41.AtlasAttachmentLoader(atlas));
        using var stream = new MemoryStream(bytes, writable: false);
        var data = loader.ReadSkeletonData(stream);
        return CreateInfo(
            "Spine 4.1 binary skeleton",
            data.Bones.Select(bone => bone.Name),
            data.Slots.Select(slot => slot.Name),
            data.Animations.Select(animation => animation.Name));
    }

    private static Live2DModel.SkeletonInfo CreateInfo(
        string kind,
        IEnumerable<string> bones,
        IEnumerable<string> slots,
        IEnumerable<string> animations)
    {
        var boneNames = bones.ToArray();
        var slotNames = slots.ToArray();
        var animationNames = animations.ToArray();
        return new Live2DModel.SkeletonInfo(
            kind,
            boneNames.Length,
            slotNames.Length,
            animationNames.Length,
            JoinNames(boneNames),
            JoinNames(slotNames),
            JoinNames(animationNames));
    }

    private static Live2DModel.SkeletonInfo Empty(string message) =>
        new("Unsupported Spine skeleton", 0, 0, 0, message, message, message);

    private static string JoinNames(IReadOnlyList<string> names) =>
        names.Count == 0
            ? "None"
            : string.Join(", ", names.Take(20)) + (names.Count > 20 ? $" … (+{names.Count - 20})" : string.Empty);

    private sealed class NoTextureLoader40 : AssetStudioMobile.Spine40.TextureLoader
    {
        public void Load(AssetStudioMobile.Spine40.AtlasPage page, string path) =>
            page.rendererObject = path;

        public void Unload(object texture) { }
    }

    private sealed class NoTextureLoader41 : AssetStudioMobile.Spine41.TextureLoader
    {
        public void Load(AssetStudioMobile.Spine41.AtlasPage page, string path) =>
            page.rendererObject = path;

        public void Unload(object texture) { }
    }
}
