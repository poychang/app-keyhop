namespace KeyHop.Core;

public enum SetupStep
{
    Enable,
    Pair,
    Authorize,
    Use
}

public enum SetupStatus
{
    Pending,
    Current,
    Done
}

public readonly record struct SetupInputs(
    bool ServiceRunning,
    bool ReceiverHasChannels,
    bool Authorized,
    ReceiverState State,
    bool Remote);

// Drives the guided steps: exactly one step is current until everything is done.
public static class SetupProgress
{
    public static IReadOnlyList<(SetupStep Step, SetupStatus Status)> Evaluate(SetupInputs inputs)
    {
        int current;
        if (!inputs.ServiceRunning || inputs.State == ReceiverState.Unavailable)
            current = (int)SetupStep.Enable;
        else if (!inputs.Authorized && !inputs.Remote && !inputs.ReceiverHasChannels)
            current = (int)SetupStep.Pair;
        else if (!inputs.Authorized && !inputs.Remote)
            current = (int)SetupStep.Authorize;
        else if (inputs.Remote)
            current = 4;
        else if (inputs.State == ReceiverState.Ready)
            current = (int)SetupStep.Use;
        else
            current = (int)SetupStep.Pair;

        var steps = new (SetupStep, SetupStatus)[4];
        for (int index = 0; index < steps.Length; index++)
            steps[index] = ((SetupStep)index, index < current ? SetupStatus.Done : index == current ? SetupStatus.Current : SetupStatus.Pending);
        return steps;
    }
}
