using WoodFlow.Application.DTOs;

namespace WoodFlow.Application.Interfaces;

public interface IOwnerNotificationRepository
{
    Task<OwnerNotificationFeedDto> GetRecentAsync(int limit, CancellationToken ct);
    Task<bool> MarkReadAsync(long notificationId, CancellationToken ct);
    Task<int> MarkAllReadAsync(CancellationToken ct);
}
