using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;

using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

using XperienceCommunity.FusionCache.Caching.TagHelpers;
using XperienceCommunity.FusionCache.TagHelpers;

using ZiggyCreatures.Caching.Fusion;

namespace XperienceCommunity.FusionCache.Caching.Services;

/// <summary>
/// Fusion cache tag helper service.
/// </summary>
public partial class FusionCacheTagHelperService : IDisposable
{
    private static readonly string csrfTokenID = "__RequestVerificationToken";
    private readonly ILogger<FusionCacheTagHelperService> logger;
    private readonly IFusionCache fusionCache;
    private readonly HtmlEncoder htmlEncoder;
    private readonly ConcurrentDictionary<string, Task<RenderResult>> workers = new(StringComparer.Ordinal);
    // Only local markers are stored here, never HTML. A separate size-limited cache
    // bounds bookkeeping without changing the application's shared memory cache.
    private readonly MemoryCache uncacheableFragments = new(new MemoryCacheOptions { SizeLimit = 1024 });

    /// <summary>
    /// Initializes a new instance of the <see cref="FusionCacheTagHelperService"/> class.
    /// </summary>
    /// <param name="logger">The <see cref="ILogger{TCategoryName}"/>.</param>
    /// <param name="fusionCache">The <see cref="IFusionCache"/> instance.</param>
    /// <param name="htmlEncoder">The <see cref="HtmlEncoder"/> used to encode cache content.</param>
    public FusionCacheTagHelperService(
        ILogger<FusionCacheTagHelperService> logger,
        IFusionCache fusionCache,
        HtmlEncoder htmlEncoder)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(fusionCache);
        ArgumentNullException.ThrowIfNull(htmlEncoder);

        this.logger = logger;
        this.fusionCache = fusionCache;
        this.htmlEncoder = htmlEncoder;
    }

    /// <summary>
    /// Processes the html content of a distributed cache tag helper.
    /// </summary>
    /// <param name="tagHelperOutput">The <see cref="TagHelperOutput" />.</param>
    /// <param name="key">The key in the storage.</param>
    /// <param name="options">Cache options.</param>
    /// <returns>A cached or new content for the cache tag helper.</returns>
    public ValueTask<HtmlString> ProcessContentAsync(
        TagHelperOutput tagHelperOutput,
        FusionCacheTagKey key,
        XperienceFusionCacheTagHelperOptions options) =>
        ProcessContentAsync(tagHelperOutput, key, options, CancellationToken.None);

    /// <summary>
    /// Processes cached content while allowing the current request to cancel its wait.
    /// </summary>
    /// <param name="tagHelperOutput">The <see cref="TagHelperOutput" />.</param>
    /// <param name="key">The key in the storage.</param>
    /// <param name="options">Cache options.</param>
    /// <param name="cancellationToken">The current request's cancellation token.</param>
    /// <returns>A cached or newly rendered fragment.</returns>
    public async ValueTask<HtmlString> ProcessContentAsync(
        TagHelperOutput tagHelperOutput,
        FusionCacheTagKey key,
        XperienceFusionCacheTagHelperOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Coordination must use the same resolved variation values as cache storage.
        // Generate the key before installing a worker, in case key generation fails.
        string storageKey = key.GenerateHashedKey();
        if (uncacheableFragments.TryGetValue(storageKey, out _))
        {
            // Each request still renders its own personalized content or form tokens.
            // Do not renew the marker: changed content must be reconsidered periodically.
            return await GetTagHelperContent(tagHelperOutput, cancellationToken);
        }

        try
        {
            var memoryOptions = fusionCache.CreateEntryOptions(storageKey, duration: options.Duration);
            memoryOptions.SkipDistributedCacheRead = true;
            memoryOptions.AllowStaleOnReadOnly = false;
            var cached = await TryReadFragmentAsync(storageKey, memoryOptions, options, cancellationToken);
            if (cached is not null)
            {
                return cached;
            }

            return await ProcessMissAsync(tagHelperOutput, storageKey, options, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Log.TagHelperContentProcessingException(logger, storageKey, exception);
            throw;
        }
    }

    private async ValueTask<HtmlString?> TryReadFragmentAsync(
        string storageKey,
        FusionCacheEntryOptions entryOptions,
        XperienceFusionCacheTagHelperOptions options,
        CancellationToken cancellationToken)
    {
        var entry = await fusionCache.TryGetAsync<HtmlString>(storageKey, entryOptions, cancellationToken);
        return entry.HasValue && entry.Value is { } content && IsCacheable(content.ToString().AsMemory(), options.CacheabilityRules)
            ? content
            : null;
    }

    private async ValueTask<HtmlString> ProcessMissAsync(
        TagHelperOutput tagHelperOutput,
        string storageKey,
        XperienceFusionCacheTagHelperOptions options,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!workers.TryGetValue(storageKey, out var worker))
            {
                var completion = new TaskCompletionSource<RenderResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                worker = workers.GetOrAdd(storageKey, completion.Task);
                if (ReferenceEquals(worker, completion.Task))
                {
                    return await ReadOrRenderAsync(tagHelperOutput, storageKey, options, completion, cancellationToken);
                }
            }

            var result = await worker.WaitAsync(cancellationToken);
            if (result.Content is { } sharedContent)
            {
                if (IsCacheable(sharedContent.ToString().AsMemory(), options.CacheabilityRules))
                {
                    return sharedContent;
                }

                // This request has stricter rules than the owner.
                return await GetTagHelperContent(tagHelperOutput, cancellationToken);
            }

            if (result.IsUncacheable)
            {
                // Never share form tokens or other request-specific HTML, even if
                // the bounded marker cache could not retain this key.
                return await GetTagHelperContent(tagHelperOutput, cancellationToken);
            }

            // The owner failed or was cancelled. Compete for one replacement
            // worker instead of sending every waiter through rendering at once.
        }
    }

    private async ValueTask<HtmlString> ReadOrRenderAsync(
        TagHelperOutput tagHelperOutput,
        string storageKey,
        XperienceFusionCacheTagHelperOptions options,
        TaskCompletionSource<RenderResult> completion,
        CancellationToken cancellationToken)
    {
        RenderResult completedResult = default;
        try
        {
            // Another owner may have marked this key after our first check, then
            // finished before we installed this worker. Avoid a redundant lookup.
            if (uncacheableFragments.TryGetValue(storageKey, out _))
            {
                completedResult = new(null, IsUncacheable: true);
                return await GetTagHelperContent(tagHelperOutput, cancellationToken);
            }

            // L2 hits are promoted into L1 using the read options. Keep the fragment's
            // lifetime on reads as well as writes instead of using the global default.
            var entryOptions = fusionCache.CreateEntryOptions(storageKey, duration: options.Duration);
            var cached = await TryReadFragmentAsync(storageKey, entryOptions, options, cancellationToken);
            if (cached is not null)
            {
                completedResult = new(cached, IsUncacheable: false);
                return cached;
            }

            var content = await GetTagHelperContent(tagHelperOutput, cancellationToken);
            if (!IsCacheable(content.ToString().AsMemory(), options.CacheabilityRules))
            {
                uncacheableFragments.Set(storageKey, true, new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30),
                    Size = 1
                });
                completedResult = new(null, IsUncacheable: true);
                return content;
            }

            await fusionCache.SetAsync(storageKey, content, entryOptions,
                tags: options.CacheDependencies, token: cancellationToken);

            completedResult = new(content, IsUncacheable: false);
            return content;
        }
        finally
        {
            // Only the request that installed this worker removes it. No rendering or
            // other fallible asynchronous work belongs here: every waiter must be released.
            workers.TryRemove(storageKey, out _);
            completion.TrySetResult(completedResult);
        }
    }

    private readonly record struct RenderResult(HtmlString? Content, bool IsUncacheable);

    /// <summary>
    /// Releases the local fragment bookkeeping when the service is disposed.
    /// </summary>
    public void Dispose() => uncacheableFragments.Dispose();

    private async Task<HtmlString> GetTagHelperContent(TagHelperOutput output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var processedContent = await output.GetChildContentAsync();
        cancellationToken.ThrowIfCancellationRequested();

        var stringBuilder = new StringBuilder();
        using (var writer = new StringWriter(stringBuilder))
        {
            processedContent.WriteTo(writer, htmlEncoder);
        }

        return new HtmlString(stringBuilder.ToString());
    }

    private static bool IsCacheable(ReadOnlyMemory<char> value, IEnumerable<Func<ReadOnlyMemory<char>, bool>>? cacheabilityRules = null)
    {
        bool cacheable = value.Span.IndexOf(csrfTokenID) <= -1;

        if (!cacheable || cacheabilityRules is null)
        {
            return cacheable;
        }

        foreach (var rule in cacheabilityRules)
        {
            if (!rule(value))
            {
                return false;
            }
        }

        return true;
    }

    private static partial class Log
    {
        [LoggerMessage(1, LogLevel.Error, "Couldn't read or render cached content for key {Key}.", EventName = "TagHelperContentProcessingException")]
        public static partial void TagHelperContentProcessingException(ILogger logger, string key, Exception exception);
    }
}
