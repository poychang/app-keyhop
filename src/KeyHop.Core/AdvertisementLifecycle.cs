namespace KeyHop.Core;

public enum AdvertisementStatus
{
    Created,
    Started,
    Aborted,
    Stopped,
    Incomplete
}

public enum AdvertisementProgress
{
    Waiting,
    Started,
    Failed
}

public sealed class AdvertisementLifecycle
{
    public AdvertisementProgress Progress { get; private set; }
    public AdvertisementStatus LastStatus { get; private set; }

    public AdvertisementProgress Observe(AdvertisementStatus status, bool hasError = false)
    {
        LastStatus = status;
        if (Progress == AdvertisementProgress.Failed)
            return Progress;

        Progress = hasError ? AdvertisementProgress.Failed : status switch
        {
            AdvertisementStatus.Started => AdvertisementProgress.Started,
            // Windows can report Aborted/Success before the first Started event.
            AdvertisementStatus.Aborted when Progress == AdvertisementProgress.Waiting => AdvertisementProgress.Waiting,
            AdvertisementStatus.Created when Progress == AdvertisementProgress.Waiting => AdvertisementProgress.Waiting,
            _ => AdvertisementProgress.Failed
        };
        return Progress;
    }
}
