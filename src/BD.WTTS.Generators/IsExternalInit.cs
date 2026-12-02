// ReSharper disable once CheckNamespace
namespace System.Runtime.CompilerServices;

/// <summary>
/// netstandard2.0 不包含此类型，编译器需要它才能生成 record 与 init 访问器
/// </summary>
internal static class IsExternalInit
{
}
