using CMS.Base;
using CMS.ContentEngine;

namespace XperienceCommunity.FusionCache.EventHooks.ContentItem;

/// <summary>
/// Invalidates cached reusable content and selections when an item is unpublished.
/// </summary>
internal sealed class ContentItemAfterUnpublishEventHandler : IAsyncEventHandler<AfterUnpublishContentItemEvent>
{
    private readonly ContentItemCacheInvalidator invalidator;

    /// <summary>
    /// Initializes a new instance of the <see cref="ContentItemAfterUnpublishEventHandler"/> class.
    /// </summary>
    public ContentItemAfterUnpublishEventHandler(ContentItemCacheInvalidator invalidator) =>
        this.invalidator = invalidator;

    /// <inheritdoc />
    public Task HandleAsync(
        AfterUnpublishContentItemEvent asyncEvent,
        CancellationToken cancellationToken) =>
        invalidator.InvalidateAsync(
            new ContentItemEventArgs(asyncEvent.Data),
            nameof(AfterUnpublishContentItemEvent),
            cancellationToken);
}
