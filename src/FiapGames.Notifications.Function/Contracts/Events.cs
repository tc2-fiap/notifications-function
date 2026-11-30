namespace FiapGames.Contracts;

// Fixed cross-service event contracts — see instructions.md §8. Duplicated
// verbatim (namespace + shape) into every service that publishes or
// consumes them; see notes.md 21. Must match users-api / payments-api.
public enum PaymentStatus
{
    Approved,
    Rejected
}

public sealed record UserCreatedEvent(Guid UserId, string Name, string Email);

public sealed record PaymentProcessedEvent(Guid OrderId, Guid UserId, PaymentStatus Status);
