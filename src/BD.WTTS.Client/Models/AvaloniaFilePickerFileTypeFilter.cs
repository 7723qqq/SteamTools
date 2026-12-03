namespace BD.WTTS.Models;

public sealed class AvaloniaFilePickerFileTypeFilter : IFilePickerFileType
{
    public IEnumerable<Item> Values { get; }

    public AvaloniaFilePickerFileTypeFilter(
        IEnumerable<Item> values)
    {
        Values = values;
    }

    public AvaloniaFilePickerFileTypeFilter(
        params Item[] values)
    {
        Values = values;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator AvaloniaFilePickerFileTypeFilter(Item[] values) => new(values);

    IEnumerable<string>? IFilePickerFileType.GetPlatformFileType(Platform platform)
    {
        foreach (var value in Values)
            foreach (var item in EnumeratePlatformFileType(value.Patterns, value.MimeTypes, value.AppleUniformTypeIdentifiers))
                yield return item;
    }

    /// <summary>
    /// 按 模式 → MIME → Apple UTI 的顺序展开一个文件类型，
    /// Avalonia 存储提供程序一侧的包装类型共用同一份展开逻辑
    /// </summary>
    public static IEnumerable<string> EnumeratePlatformFileType(
        IReadOnlyList<string>? patterns,
        IReadOnlyList<string>? mimeTypes,
        IReadOnlyList<string>? appleUniformTypeIdentifiers)
    {
        if (patterns != null)
            foreach (var item in patterns)
                yield return item;
        if (mimeTypes != null)
            foreach (var item in mimeTypes)
                yield return item;
        if (appleUniformTypeIdentifiers != null)
            foreach (var item in appleUniformTypeIdentifiers)
                yield return item;
    }

    public readonly record struct Item
    {
        public Item(string? name)
        {
            Name = name ?? string.Empty;
        }

        public string Name { get; }

        public IReadOnlyList<string>? Patterns { get; init; }

        public IReadOnlyList<string>? MimeTypes { get; init; }

        public IReadOnlyList<string>? AppleUniformTypeIdentifiers { get; init; }
    }
}