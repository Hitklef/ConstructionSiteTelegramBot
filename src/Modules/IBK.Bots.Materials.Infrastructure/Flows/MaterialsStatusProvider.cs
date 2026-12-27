using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Callbacks;
using IBK.Bots.Materials.Infrastructure.Deliveries;

namespace IBK.Bots.Materials.Infrastructure.Flows;

/// <summary>
/// "What did I send today?" for this module (NOTIFICATIONS §2, plan/15 §4, plan/16 §4). A request is the first record
/// in this solution that is not finished when the person put the phone down, so its state is where it stands: waiting
/// for the office 📥, on its way 🚚, delivered ✅, refused ❌, taken back ↩️. ❌ is offered while nobody has acted on it.
/// A delivery note sent today is listed beside them, with ✅ / ❌ while it is still the foreman's to answer.
/// </summary>
internal sealed class MaterialsStatusProvider(RequestService requests, DeliveryService deliveries, ITexts texts) : IProcessingStatusProvider
{
    public string ModuleCode => ModuleCodes.Materials;

    public async Task<IReadOnlyList<ProcessingItem>> TodayAsync(long userId, DateOnly day, string language, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<Request> today = await requests.OfDayAsync(userId, day, cancellationToken);
        List<ProcessingItem> items = new(today.Count);

        foreach (Request request in today)
        {
            IReadOnlyList<ScreenButton>? actions = request.Cancellable.Any()
                ? [new ScreenButton(texts.Resolve("materials.statuses.cancel", language, request.PublicId), MaterialsCallbacks.Cancel(request.Id))]
                : null;

            items.Add(new ProcessingItem(
                MaterialsSubjects.Request,
                request.Id,
                State(request.Status),
                requests.Cards.Header(request, language),
                request.CreatedAt,
                actions));
        }

        foreach (Delivery delivery in await deliveries.OfDayAsync(userId, day, cancellationToken))
        {
            items.Add(new ProcessingItem(
                MaterialsSubjects.Delivery,
                delivery.Id,
                DeliveryState(delivery.Status),
                deliveries.Cards.Line(delivery, language),
                delivery.CreatedAt));
        }

        return items;
    }

    /// <summary>A delivery note's own status in the platform's vocabulary (NOTIFICATIONS §2).</summary>
    internal static string DeliveryState(string status) => status switch
    {
        DeliveryStatuses.Recognizing => ProcessingStates.Processing,
        DeliveryStatuses.AwaitingOffice => ProcessingStates.AwaitingOffice,
        DeliveryStatuses.Posted => ProcessingStates.Done,
        DeliveryStatuses.Rejected => ProcessingStates.Rejected,
        DeliveryStatuses.Unreadable => ProcessingStates.Failed,
        DeliveryStatuses.Reversed => ProcessingStates.Cancelled,
        _ => ProcessingStates.Processing,
    };

    /// <summary>The module's own status in the platform's vocabulary (NOTIFICATIONS §2).</summary>
    internal static string State(string status) => status switch
    {
        RequestStatuses.New => ProcessingStates.AwaitingOffice,
        RequestStatuses.Approved or RequestStatuses.Ordered or RequestStatuses.Partial => ProcessingStates.InProgress,
        RequestStatuses.Done => ProcessingStates.Done,
        RequestStatuses.Rejected => ProcessingStates.Rejected,
        RequestStatuses.Cancelled => ProcessingStates.Cancelled,
        _ => ProcessingStates.AwaitingOffice,
    };
}
