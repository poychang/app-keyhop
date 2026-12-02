using Xunit;

namespace KeyHop.Core.Tests;

public sealed class PairingGuidanceTests
{
    private static readonly ReceiverCandidate Intended = new("test-a", "Tablet", true, true, true, true);

    [Fact]
    public void RecheckUsesTheSelectedIdentityNotItsOldListPositionOrName()
    {
        var other = Intended with { Id = "test-b", Name = "Other" };
        Assert.Null(Intended.SelectionError([other, Intended], null));
        Assert.NotNull(Intended.SelectionError([other with { Name = Intended.Name }], null));
        Assert.NotNull(Intended.SelectionError([Intended with { Name = "Renamed" }], null));
        Assert.NotNull(Intended.SelectionError([Intended, other with { Name = "tablet" }], null));
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void PreviouslyReadyEntryCannotBypassLivePairingAndChannelChecks(bool paired, bool keyboard, bool mouse)
    {
        var live = Intended with { Paired = paired, Keyboard = keyboard, Mouse = mouse };
        Assert.NotNull(Intended.SelectionError([live], null));
    }

    [Fact]
    public void RememberedIdentityDisambiguatesButNeverSupersedesLiveChannels()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "receiver.dat");
        var store = new RememberedReceiver(path);
        try
        {
            Assert.Null(store.Load());
            store.Save(Intended.Id);
            var reopened = new RememberedReceiver(path);
            var record = Assert.IsType<byte[]>(reopened.Load());
            var sameName = Intended with { Id = "test-b" };
            Assert.Null(Intended.SelectionError([sameName, Intended], record));
            Assert.NotNull(sameName.SelectionError([sameName, Intended], record));
            Assert.NotNull(Intended.SelectionError([Intended with { Mouse = false }], record));
            Assert.Throws<InvalidOperationException>(() => reopened.Save(sameName.Id));
            Assert.Equal(record, reopened.Load());
            reopened.Clear();
            Assert.Null(store.Load());
            reopened.Save(sameName.Id);
            Assert.False(RememberedReceiver.Matches(reopened.Load()!, Intended.Id));
        }
        finally
        {
            File.Delete(path);
            dir.Delete();
        }
    }

    [Fact]
    public void DamagedRecordBlocksSelectionUntilExplicitlyForgotten()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "receiver.dat");
        var store = new RememberedReceiver(path);
        try
        {
            File.WriteAllBytes(path, [1]);
            Assert.Throws<InvalidDataException>(() => store.Load());
            Assert.Throws<InvalidDataException>(() => store.Save(Intended.Id));
            store.Clear();
            Assert.Null(store.Load());
        }
        finally
        {
            File.Delete(path);
            dir.Delete();
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData("1", false)]
    public void OnlyMissingOrExplicitlyPermissivePolicyAllowsTheLiveCheck(object? policy, bool canContinue) =>
        Assert.Equal(canContinue, StartupDiagnostic.AdvertisingPolicy(policy).CanContinue);

    [Fact]
    public void DockEvidenceTakesPrecedenceAndMissingContainerRequiresOperatorConfirmation()
    {
        Guid system = new("00000000-0000-0000-ffff-ffffffffffff");
        Assert.False(StartupDiagnostic.AdapterLocation(true, system).CanContinue);
        Assert.Contains("無法確認時請勿執行", StartupDiagnostic.AdapterLocation(false, null).Message);
        Assert.True(StartupDiagnostic.AdapterLocation(false, system).CanContinue);
    }
}
