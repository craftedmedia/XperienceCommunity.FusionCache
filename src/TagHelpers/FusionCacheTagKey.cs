using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.TagHelpers.Cache;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Primitives;

using XperienceCommunity.FusionCache.Caching.TagHelpers;
using XperienceCommunity.FusionCache.Services;

namespace XperienceCommunity.FusionCache.TagHelpers;
/// <summary>
/// Cache tag key, modified and based on the <see cref="CacheTagKey"/> type.
/// </summary>
public class FusionCacheTagKey : IEquatable<FusionCacheTagKey>
{
    private const string CacheKeyTokenSeparator = "||";
    private const string VaryByName = "VaryBy";
    private const string VaryByHeaderName = "VaryByHeader";
    private const string VaryByQueryName = "VaryByQuery";
    private const string VaryByRouteName = "VaryByRoute";
    private const string VaryByCookieName = "VaryByCookie";
    private const string VaryByUserName = "VaryByUser";
    private const string VaryByCulture = "VaryByCulture";
    private const string VaryByOptionTypes = "VaryByOptionTypes";

    private static readonly char[] attributeSeparator = new[] { ',' };
    private static readonly Func<IRequestCookieCollection, string, string> cookieAccessor = (c, key) => c[key]!;
    private static readonly Func<IHeaderDictionary, string, string> headerAccessor = (c, key) => c[key]!;
    private static readonly Func<IQueryCollection, string, string> queryAccessor = (c, key) => c[key]!;
    private static readonly Func<RouteValueDictionary, string, string> routeValueAccessor = (c, key) => Convert.ToString(c[key], CultureInfo.InvariantCulture)!;

    private readonly string prefix;
    private readonly string? varyBy;
    private readonly TimeSpan? duration;
    private readonly IList<KeyValuePair<string, string>> headers;
    private readonly IList<KeyValuePair<string, string>> queries;
    private readonly IList<KeyValuePair<string, string>> routeValues;
    private readonly IList<KeyValuePair<string, string>> cookies;
    private readonly bool varyByUser;
    private readonly bool varyByCulture;
    private readonly string?[] varyByOptionValues;
    private readonly string username = string.Empty;
    private readonly CultureInfo? requestCulture;
    private readonly CultureInfo? requestUICulture;

    private string? generatedKey;
    private int? hashcode;

    /// <summary>
    /// Initializes a new instance of the <see cref="FusionCacheTagKey"/> class.
    /// </summary>
    /// <param name="tagHelper">Instance of the <see cref="XperienceFusionCacheTagHelper"/>.</param>
    /// <param name="context">Instance of the <see cref="TagHelperContext"/>.</param>
    /// <param name="cacheVaryByOptionService">Instance of the <see cref="CacheVaryByOptionService"/>.</param>
    public FusionCacheTagKey(XperienceFusionCacheTagHelper tagHelper, TagHelperContext context, CacheVaryByOptionService cacheVaryByOptionService)
    {
        Key = tagHelper.Name;
        prefix = nameof(XperienceFusionCacheTagHelper);

        var httpContext = tagHelper.ViewContext.HttpContext;
        var request = httpContext.Request;

        duration = tagHelper.Duration;
        varyBy = tagHelper.VaryBy;
        cookies = ExtractCollection(tagHelper.VaryByCookie, request.Cookies, cookieAccessor);
        headers = ExtractCollection(tagHelper.VaryByHeader, request.Headers, headerAccessor);
        queries = ExtractCollection(tagHelper.VaryByQuery, request.Query, queryAccessor);
        routeValues = ExtractCollection(tagHelper.VaryByRoute, tagHelper.ViewContext.RouteData.Values, routeValueAccessor);
        varyByUser = tagHelper.VaryByUser;
        varyByCulture = tagHelper.VaryByCulture;
        // Capture each custom value once in the creating request. Key equality,
        // hashing and storage must all use the same immutable variation values.
        varyByOptionValues = cacheVaryByOptionService.GetVaryByOptions(tagHelper.VaryByOptionTypes)
            .Select(option => option?.GetKey())
            .ToArray();

        if (varyByUser)
        {
            username = httpContext.User?.Identity?.Name ?? string.Empty;
        }

        if (varyByCulture)
        {
            requestCulture = CultureInfo.CurrentCulture;
            requestUICulture = CultureInfo.CurrentUICulture;
        }
    }

    /// <summary>
    /// Gets the cache tag key.
    /// </summary>
    internal string Key { get; }

    /// <summary>
    /// Creates a <see cref="string"/> representation of the key.
    /// </summary>
    /// <returns>A <see cref="string"/> uniquely representing the key.</returns>
    public string GenerateKey()
    {
        // Caching as the key is immutable and it can be called multiple times during a request.
        if (generatedKey != null)
        {
            return generatedKey;
        }

        var builder = new StringBuilder(prefix);
        builder
            .Append(CacheKeyTokenSeparator)
            .Append(Key);

        if (!string.IsNullOrEmpty(varyBy))
        {
            builder
                .Append(CacheKeyTokenSeparator)
                .Append(VaryByName)
                .Append(CacheKeyTokenSeparator)
                .Append(varyBy);
        }

        AddStringCollection(builder, VaryByCookieName, cookies);
        AddStringCollection(builder, VaryByHeaderName, headers);
        AddStringCollection(builder, VaryByQueryName, queries);
        AddStringCollection(builder, VaryByRouteName, routeValues);
        AddVaryByOptionCollection(builder, VaryByOptionTypes, varyByOptionValues);

        if (varyByUser)
        {
            builder
                .Append(CacheKeyTokenSeparator)
                .Append(VaryByUserName)
                .Append(CacheKeyTokenSeparator)
                .Append(username);
        }

        if (varyByCulture)
        {
            builder
                .Append(CacheKeyTokenSeparator)
                .Append(VaryByCulture)
                .Append(CacheKeyTokenSeparator)
                .Append(requestCulture)
                .Append(CacheKeyTokenSeparator)
                .Append(requestUICulture);
        }

        generatedKey = builder.ToString();

        return generatedKey;
    }

    /// <summary>
    /// Creates a hashed value of the key.
    /// </summary>
    /// <returns>A cryptographic hash of the key.</returns>
    public string GenerateHashedKey()
    {
        string key = GenerateKey();

        // The key is typically too long to be useful, so we use a cryptographic hash
        // as the actual key (better randomization and key distribution, so small vary
        // values will generate dramatically different keys).
        byte[] contentBytes = Encoding.UTF8.GetBytes(key);
        byte[] hashedBytes = SHA256.HashData(contentBytes);

        return Convert.ToBase64String(hashedBytes);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj)
    {
        if (obj is FusionCacheTagKey other)
        {
            return Equals(other);
        }

        return false;
    }

    /// <inheritdoc />
    public bool Equals(FusionCacheTagKey? other) =>
        other is not null &&
        duration == other.duration &&
        string.Equals(GenerateKey(), other.GenerateKey(), StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() =>
        hashcode ??= HashCode.Combine(duration, StringComparer.Ordinal.GetHashCode(GenerateKey()));

    private static IList<KeyValuePair<string, string>> ExtractCollection<TSourceCollection>(
        string? keys,
        TSourceCollection collection,
        Func<TSourceCollection, string, string> accessor)
    {
        if (string.IsNullOrEmpty(keys))
        {
            return null!;
        }

        var tokenizer = new StringTokenizer(keys, attributeSeparator);

        var result = new List<KeyValuePair<string, string>>();

        foreach (var item in tokenizer)
        {
            var trimmedValue = item.Trim();

            if (trimmedValue.Length != 0)
            {
                string value = accessor(collection, trimmedValue.Value!);

                result.Add(new KeyValuePair<string, string>(trimmedValue.Value!, value ?? string.Empty));
            }
        }

        return result;
    }

    private static void AddStringCollection(
        StringBuilder builder,
        string collectionName,
        IList<KeyValuePair<string, string>> values)
    {
        if (values == null || values.Count == 0)
        {
            return;
        }

        // keyName(param1=value1||param2=value2)
        builder
            .Append(CacheKeyTokenSeparator)
            .Append(collectionName)
            .Append('(');

        for (int i = 0; i < values.Count; i++)
        {
            var item = values[i];

            if (i > 0)
            {
                builder.Append(CacheKeyTokenSeparator);
            }

            builder
                .Append(item.Key)
                .Append(CacheKeyTokenSeparator)
                .Append(item.Value);
        }

        builder.Append(')');
    }

    private static void AddVaryByOptionCollection(
        StringBuilder builder,
        string collectionName,
        IReadOnlyList<string?> values)
    {
        if (values.Count == 0)
        {
            return;
        }

        // keyName(value1||value2)
        builder
            .Append(CacheKeyTokenSeparator)
            .Append(collectionName)
            .Append('(');

        for (int i = 0; i < values.Count; i++)
        {
            string? key = values[i];

            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            if (i > 0)
            {
                builder.Append(CacheKeyTokenSeparator);
            }

            builder
                .Append(key)
                .Append(CacheKeyTokenSeparator);
        }

        builder.Append(')');
    }
}
