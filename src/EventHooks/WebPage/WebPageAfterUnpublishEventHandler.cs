using CMS.Base;
using CMS.Websites;

namespace XperienceCommunity.FusionCache.EventHooks.WebPage;

/// <summary>
/// Invalidates cached web page content and selections when a page is unpublished.
/// </summary>
internal sealed class WebPageAfterUnpublishEventHandler : IAsyncEventHandler<AfterUnpublishWebPageEvent>
{
    private readonly WebPageCacheInvalidator invalidator;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebPageAfterUnpublishEventHandler"/> class.
    /// </summary>
    public WebPageAfterUnpublishEventHandler(WebPageCacheInvalidator invalidator) =>
        this.invalidator = invalidator;

    /// <inheritdoc />
    public Task HandleAsync(
        AfterUnpublishWebPageEvent asyncEvent,
        CancellationToken cancellationToken) =>
        invalidator.InvalidateAsync(
            new WebPageEventArgs(asyncEvent.Data),
            nameof(AfterUnpublishWebPageEvent),
            cancellationToken);
}
