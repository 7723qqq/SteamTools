// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.Http/LifeTimeKey.cs

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 生命周期的 Key
/// </summary>
readonly struct LifeTimeKey : IEquatable<LifeTimeKey>
{
    /// <summary>
    /// 域名
    /// </summary>
    public string Domain { get; }

    /// <summary>
    /// 域名配置
    /// </summary>
    public IDomainConfig DomainConfig { get; }

    public LifeTimeKey(string domain, IDomainConfig domainConfig)
    {
        Domain = domain;
        DomainConfig = domainConfig;
    }

    public bool Equals(LifeTimeKey other)
        => string.Equals(Domain, other.Domain, StringComparison.OrdinalIgnoreCase) &&
           EqualityComparer<IDomainConfig>.Default.Equals(DomainConfig, other.DomainConfig);

    public override bool Equals(object? obj) => obj is LifeTimeKey other && Equals(other);

    public override int GetHashCode()
        => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(Domain), DomainConfig);
}