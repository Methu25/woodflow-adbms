namespace WoodFlow.Application.DTOs;

public sealed record OwnerNotificationDto(
    string NotificationId,
    int? ActorUserId,
    string ActorName,
    string ActionType,
    string EntityName,
    string? EntityId,
    string Message,
    bool IsRead,
    DateTimeOffset CreatedAt);

public sealed record OwnerNotificationFeedDto(
    int UnreadCount,
    IReadOnlyList<OwnerNotificationDto> Items);
