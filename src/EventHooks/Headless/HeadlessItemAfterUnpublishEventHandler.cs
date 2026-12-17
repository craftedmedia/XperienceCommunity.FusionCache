using CMS.Base;
using CMS.Headless;

namespace XperienceCommunity.FusionCache.EventHooks.Headless;

/// <summary>
/// Invalidates cached headless content and selections when an item is unpublished.
/// </summary>
internal sealed class HeadlessItemAfterUnpublishEventHandler : IAsyncEventHandler<AfterUnpublishHeadlessItemEvent>
{
    private readonly HeadlessItemCacheInvalidator invalidator;

    /// <summary>
    /// Initializes a new instance of the <see cref="HeadlessItemAfterUnpublishEventHandler"/> class.
    /// </summary>
    public HeadlessItemAfterUnpublishEventHandler(HeadlessItemCacheInvalidator invalidator) =>
        this.invalidator = invalidator;

    /// <inheritdoc />
    public Task HandleAsync(
        AfterUnpublishHeadlessItemEvent asyncEvent,
        CancellationToken cancellationToken) =>
        invalidator.InvalidateAsync(
            new HeadlessItemEventArgs(asyncEvent.Data),
            nameof(AfterUnpublishHeadlessItemEvent),
            cancellationToken);
}
