namespace KeyHop.Core;

public enum ReceiverState
{
    Unavailable,
    AwaitingAuthorization,
    AwaitingPairing,
    AwaitingChannels,
    Suspended,
    Ready
}

public readonly record struct ReceiverSnapshot(
    bool Advertising,
    string? AuthorizedDeviceId,
    bool Paired,
    bool Connected,
    string? KeyboardDeviceId,
    string? MouseDeviceId,
    bool Suspended);

public static class ReceiverReadiness
{
    public static ReceiverState Evaluate(ReceiverSnapshot snapshot)
    {
        if (!snapshot.Advertising)
            return ReceiverState.Unavailable;
        if (string.IsNullOrEmpty(snapshot.AuthorizedDeviceId))
            return ReceiverState.AwaitingAuthorization;
        if (!snapshot.Paired)
            return ReceiverState.AwaitingPairing;
        if (!snapshot.Connected ||
            snapshot.KeyboardDeviceId != snapshot.AuthorizedDeviceId ||
            snapshot.MouseDeviceId != snapshot.AuthorizedDeviceId)
            return ReceiverState.AwaitingChannels;
        return snapshot.Suspended ? ReceiverState.Suspended : ReceiverState.Ready;
    }
}
