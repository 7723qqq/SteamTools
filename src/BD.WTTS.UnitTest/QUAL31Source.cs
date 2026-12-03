using System.Text.RegularExpressions;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL31 源码守卫的公共工具
/// </summary>
/// <remarks>
/// <para>
/// 本任务（QUAL31）只做「纯重构、严格保序」的方法抽取，抽取后的代码无法用单元测试直接驱动
/// （依赖 IPC、Kestrel、hosts 文件、Steam 客户端等）。因此用两类守卫把拆分前后的行为钉住：
/// </para>
/// <list type="bullet">
/// <item>顺序守卫：<see cref="AssertInOrder"/> 按方法体里的地标出现顺序断言，抽取只允许把语句搬进
/// 新方法、不允许改变它们之间的先后关系；</item>
/// <item>语句块快照：<see cref="AssertBlock"/> 断言拆分前的一段连续语句在拆分后仍然原样存在于文件里
/// （忽略空白与注释），语句被删除、改写或打乱都会失败。</item>
/// </list>
/// <para>
/// 地标与快照都写成「拆分前后的两种写法」或「只依赖语句本身」，所以这些用例在拆分之前就是绿的，
/// 拆分之后必须继续是绿的。
/// </para>
/// </remarks>
internal static class QUAL31Source
{
    static readonly Dictionary<string, string> rawCache = new(StringComparer.Ordinal);
    static readonly Dictionary<string, string> codeCache = new(StringComparer.Ordinal);
    static readonly Dictionary<string, string> statementsCache = new(StringComparer.Ordinal);

    /// <summary>
    /// 读取生产源码原文（从测试输出目录向上找到仓库根）
    /// </summary>
    public static string Raw(params string[] relativePath)
    {
        var key = string.Join('/', relativePath);
        if (rawCache.TryGetValue(key, out var cached))
            return cached;

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, Path.Combine(relativePath));
            if (File.Exists(candidate))
                return rawCache[key] = File.ReadAllText(candidate);
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"从测试输出目录向上找不到 {key}。");
    }

    /// <summary>
    /// 去掉注释与字符串字面量的源码（长度与原文一致），用于按大括号配平取方法体与查找代码地标
    /// </summary>
    public static string Code(params string[] relativePath)
    {
        var key = string.Join('/', relativePath);
        if (codeCache.TryGetValue(key, out var cached))
            return cached;
        return codeCache[key] = Normalize(Raw(relativePath), blankStrings: true);
    }

    /// <summary>
    /// 只去掉注释、保留字符串字面量的源码，用于语句块快照
    /// </summary>
    public static string Statements(params string[] relativePath)
    {
        var key = string.Join('/', relativePath);
        if (statementsCache.TryGetValue(key, out var cached))
            return cached;
        return statementsCache[key] = Normalize(Raw(relativePath), blankStrings: false);
    }

    /// <summary>
    /// 把注释（以及可选的字符串字面量）替换成等长空格，保持所有字符下标不变
    /// </summary>
    public static string Normalize(string source, bool blankStrings)
    {
        var chars = source.ToCharArray();

        void Blank(int index)
        {
            if (chars[index] != '\n' && chars[index] != '\r')
                chars[index] = ' ';
        }

        var i = 0;

        // 前进一个字符：blankStrings 为 true 时把该字符换成空格，否则原样保留
        void Step()
        {
            if (blankStrings)
                Blank(i);
            i++;
        }

        while (i < chars.Length)
        {
            var current = chars[i];

            // // 行注释
            if (current == '/' && i + 1 < chars.Length && chars[i + 1] == '/')
            {
                while (i < chars.Length && chars[i] != '\n')
                    Blank(i++);
                continue;
            }

            // /* */ 块注释
            if (current == '/' && i + 1 < chars.Length && chars[i + 1] == '*')
            {
                Blank(i++);
                Blank(i++);
                while (i < chars.Length && !(chars[i] == '*' && i + 1 < chars.Length && chars[i + 1] == '/'))
                    Blank(i++);
                if (i < chars.Length) Blank(i++);
                if (i < chars.Length) Blank(i++);
                continue;
            }

            // 字符串与字符字面量
            if (current is '"' or '\'')
            {
                var quote = current;
                var verbatim = i > 0 && chars[i - 1] == '@';
                Step();
                while (i < chars.Length)
                {
                    var inner = chars[i];
                    if (inner == '\\' && !verbatim)
                    {
                        Step();
                        if (i < chars.Length) Step();
                        continue;
                    }
                    if (inner == quote)
                    {
                        // 逐字字符串里的 "" 是转义引号
                        if (verbatim && i + 1 < chars.Length && chars[i + 1] == quote)
                        {
                            Step();
                            Step();
                            continue;
                        }
                        Step();
                        break;
                    }
                    Step();
                }
                continue;
            }

            i++;
        }

        return new string(chars);
    }

    /// <summary>
    /// 折叠所有空白，用于语句块快照比较
    /// </summary>
    public static string Flatten(string text) => Regex.Replace(text, @"\s+", " ");

    /// <summary>
    /// 按大括号配平取出 <paramref name="signature"/> 之后的方法体
    /// </summary>
    public static string GetBody(string code, string signature)
    {
        var index = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.That(index, Is.GreaterThanOrEqualTo(0), $"源码里找不到方法签名：{signature}");

        var open = code.IndexOf('{', index + signature.Length);
        Assert.That(open, Is.GreaterThanOrEqualTo(0), $"{signature} 之后没有方法体");

        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            if (code[i] == '{')
            {
                depth++;
            }
            else if (code[i] == '}')
            {
                depth--;
                if (depth == 0)
                    return code.Substring(open, i - open + 1);
            }
        }

        Assert.Fail($"{signature} 的大括号不配平");
        return string.Empty;
    }

    /// <summary>
    /// 断言一组地标按给定顺序出现；每个地标可以给多种写法（拆分前 / 拆分后），取最靠前的那一种
    /// </summary>
    public static void AssertInOrder(string body, string description, params string[][] landmarks)
    {
        var previous = -1;
        var previousName = "方法开头";
        foreach (var alternatives in landmarks)
        {
            var found = -1;
            var foundName = string.Empty;
            foreach (var alternative in alternatives)
            {
                var index = body.IndexOf(alternative, StringComparison.Ordinal);
                if (index >= 0 && (found < 0 || index < found))
                {
                    found = index;
                    foundName = alternative;
                }
            }

            Assert.That(found, Is.GreaterThan(previous),
                $"{description}：地标 [{string.Join(" | ", alternatives)}] 必须出现在 [{previousName}] 之后（当前位置 {found}，上一个地标位置 {previous}）");
            previous = found;
            previousName = foundName;
        }
    }

    /// <summary>
    /// 断言 <paramref name="lines"/> 这段连续语句仍然原样存在于文件里（忽略空白与注释）
    /// </summary>
    /// <remarks>
    /// 逐行断言：每一行必须紧跟上一行（折叠空白后最多隔一个空格），因此语句被删除、改写、打乱，
    /// 或在两行之间插入新的语句，都会让这条用例失败。
    /// </remarks>
    public static void AssertBlock(string statements, string description, params string[] lines)
        => AssertBlockAfter(statements, description, anchor: null, lines);

    /// <summary>
    /// 同 <see cref="AssertBlock"/>，但从 <paramref name="anchor"/> 之后开始找（用于第一行在文件里不唯一的语句块）
    /// </summary>
    public static void AssertBlockAfter(string statements, string description, string? anchor, params string[] lines)
    {
        var actual = Flatten(statements);
        var position = 0;
        if (anchor != null)
        {
            var flattenedAnchor = Flatten(anchor);
            var anchorIndex = actual.IndexOf(flattenedAnchor, StringComparison.Ordinal);
            Assert.That(anchorIndex, Is.GreaterThanOrEqualTo(0), $"{description}：锚点「{flattenedAnchor}」找不到");
            position = anchorIndex + flattenedAnchor.Length;
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var expected = Flatten(lines[i]);
            var index = actual.IndexOf(expected, position, StringComparison.Ordinal);
            if (index < 0)
            {
                Assert.Fail($"{description}：第 {i + 1}/{lines.Length} 行「{expected}」在" +
                    $"{(i == 0 ? "锚点之后" : $"第 {i} 行「{Flatten(lines[i - 1])}」之后")}找不到");
            }

            if (i > 0)
            {
                Assert.That(index - position, Is.LessThanOrEqualTo(1),
                    $"{description}：第 {i + 1}/{lines.Length} 行「{expected}」必须紧跟第 {i} 行「{Flatten(lines[i - 1])}」，" +
                    $"中间多出了「{actual.Substring(position, index - position)}」");
            }

            position = index + expected.Length;
        }
    }
}
