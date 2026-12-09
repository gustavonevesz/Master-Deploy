using System.IO;
using MasterDeploy.Application;
using MasterDeploy.Domain;
using MasterDeploy.Infrastructure;
using static MasterDeploy.Tests.SafetyTests;

namespace MasterDeploy.Tests;

public sealed class EngineTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("masterdeploy-tests-").FullName;

    [Theory]
    [InlineData("disconnect")]
    [InlineData("replace")]
    [InlineData("renumber")]
    [InlineData("reconnect")]
    [InlineData("letter")]
    public async Task InventoryChangesInvalidateConfirmation(string scenario)
    {
        var journal = Open();
        var inventory = new SimulatedInventory([]);
        var engine = new SimulationEngine(inventory, journal);
        var plan = await BuildPlan(engine, inventory);
        inventory.Disconnect(Usb.Number);
        switch (scenario)
        {
            case "replace": inventory.Connect(Other with { Number = Usb.Number }); break;
            case "renumber": inventory.Connect(Usb with { Number = 9 }); break;
            case "reconnect": inventory.Connect(Usb); break;
            case "letter": inventory.Connect(Usb with { Partitions = [new(1, 1 << 20, 1 << 20, "Data", "Y")] }); break;
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(engine, plan));
        Assert.Empty(journal.Read(20));
    }

    [Fact]
    public async Task EngineRejectsUnissuedAndReplacedPlans()
    {
        var journal = Open();
        var inventory = new SimulatedInventory([]);
        var engine = new SimulationEngine(inventory, journal);
        var plan = await BuildPlan(engine, inventory);
        var forged = PartitionPlanner.ForSimulation(Usb, plan.InventoryRevision, Image, DeploymentMode.Direct, Firmware.Uefi);
        var replacement = await engine.PlanAsync(Image, DeploymentMode.Direct, Firmware.Uefi, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(engine, plan));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(engine, forged));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.RunAsync(replacement, "wrong", null, null, CancellationToken.None));
        Assert.Empty(journal.Read(10));
    }

    [Theory]
    [InlineData(DeploymentMode.Direct)]
    [InlineData(DeploymentMode.Installer)]
    public async Task CompletedRunIsSingleUseAndRequiresVerification(DeploymentMode mode)
    {
        var journal = Open();
        var inventory = new SimulatedInventory([]);
        var engine = new SimulationEngine(inventory, journal);
        var plan = await BuildPlan(engine, inventory, mode);
        var running = Run(engine, plan);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(engine, plan));
        var result = await running;
        Assert.Equal(OperationState.Completed, result.State);
        Assert.Equal(OperationStep.Verifying, result.Step);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(engine, plan));
        Assert.Equal(plan.Steps.Count + 2, journal.Read(50).Count);
    }

    [Theory]
    [InlineData(OperationStep.Preparing, OperationState.Failed)]
    [InlineData(OperationStep.Formatting, OperationState.RequiresRecovery)]
    [InlineData(OperationStep.ApplyingImage, OperationState.RequiresRecovery)]
    [InlineData(OperationStep.ConfiguringBoot, OperationState.RequiresRecovery)]
    [InlineData(OperationStep.ConfiguringRecovery, OperationState.RequiresRecovery)]
    public async Task FailedStepsAreNeverReportedAsSuccess(OperationStep step, OperationState expected)
    {
        var journal = Open();
        var inventory = new SimulatedInventory([]);
        var engine = new SimulationEngine(inventory, journal);
        var plan = await BuildPlan(engine, inventory);
        var result = await engine.RunAsync(plan, plan.Confirmation, step, null, CancellationToken.None);
        Assert.Equal(expected, result.State);
        Assert.DoesNotContain(journal.Read(50), entry => entry.State == OperationState.Completed);
    }

    [Fact]
    public async Task RetryUsesNewCodeAfterSimulatedFormattingFailure()
    {
        var journal = Open();
        var inventory = new SimulatedInventory([]);
        var engine = new SimulationEngine(inventory, journal);
        var original = await BuildPlan(engine, inventory);
        var failure = await engine.RunAsync(original, original.Confirmation, OperationStep.Formatting, null, CancellationToken.None);
        Assert.Equal(OperationState.RequiresRecovery, failure.State);

        var replacement = await engine.PlanAsync(Image, DeploymentMode.Direct, Firmware.Uefi, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.RunAsync(replacement, original.Confirmation, null, null, CancellationToken.None));
        var pastedCode = $"  {replacement.Confirmation.ToLowerInvariant()}\r\n";
        var result = await engine.RunAsync(replacement, pastedCode, null, null, CancellationToken.None);
        Assert.Equal(OperationState.Completed, result.State);
    }

    [Fact]
    public async Task CancellationBeforePartitioningIsJournaled()
    {
        var journal = Open();
        var inventory = new SimulatedInventory([]);
        var engine = new SimulationEngine(inventory, journal);
        var plan = await BuildPlan(engine, inventory);
        using var cancellation = new CancellationTokenSource();
        var running = engine.RunAsync(plan, plan.Confirmation, null, null, cancellation.Token);
        cancellation.Cancel();
        Assert.Equal(OperationState.Cancelled, (await running).State);
    }

    [Fact]
    public async Task AuditFailurePreventsFirstStep()
    {
        var journal = new MissingJournal();
        var inventory = new SimulatedInventory([]);
        var engine = new SimulationEngine(inventory, journal);
        var plan = await BuildPlan(engine, inventory);
        await Assert.ThrowsAsync<IOException>(() => Run(engine, plan));
        Assert.Single(journal.Attempts);
        Assert.Null(journal.Attempts[0].Step);
    }

    [Fact]
    public void ReopeningJournalMarksInterruptedExactlyOnce()
    {
        var id = Guid.NewGuid();
        Open().Append(new(id, DateTimeOffset.UtcNow, OperationState.Running, OperationStep.Formatting, "simulação"));
        var reopened = Open();
        Assert.Equal(1, reopened.MarkInterrupted());
        Assert.Equal(0, reopened.MarkInterrupted());
        var entry = reopened.Read(1).Single();
        Assert.Equal(id, entry.Id);
        Assert.Equal(OperationState.Interrupted, entry.State);
    }

    private static async Task<DeploymentPlan> BuildPlan(SimulationEngine engine, SimulatedInventory inventory, DeploymentMode mode = DeploymentMode.Direct)
    {
        engine.CaptureBaseline();
        inventory.Connect(Usb);
        return await engine.PlanAsync(Image, mode, Firmware.Uefi, CancellationToken.None);
    }

    private static Task<OperationEvent> Run(SimulationEngine engine, DeploymentPlan plan) =>
        engine.RunAsync(plan, plan.Confirmation, null, null, CancellationToken.None);

    private LocalJournal Open() => new(Path.Combine(directory, "history.sqlite"));

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public async Task DisconnectAfterPartitioningRequiresRecoveryAndBlocksFormatting()
    {
        var journal = Open();
        var inventory = new SimulatedInventory([]);
        var engine = new SimulationEngine(inventory, journal);
        var plan = await BuildPlan(engine, inventory);
        var disconnect = new InlineProgress(entry =>
        {
            if (entry.Step == OperationStep.Partitioning)
                inventory.Disconnect(Usb.Number);
        });

        var result = await engine.RunAsync(plan, plan.Confirmation, null, disconnect, CancellationToken.None);
        Assert.Equal(OperationState.RequiresRecovery, result.State);
        Assert.DoesNotContain(journal.Read(50), entry => entry is
            { Step: OperationStep.Formatting, State: OperationState.Running });
    }

    private sealed class InlineProgress(Action<OperationEvent> handle) : IProgress<OperationEvent>
    {
        public void Report(OperationEvent value) => handle(value);
    }

    private sealed class MissingJournal : IOperationJournal
    {
        public List<OperationEvent> Attempts { get; } = [];
        public void Append(OperationEvent entry)
        {
            Attempts.Add(entry);
            throw new IOException("Falha de auditoria simulada.");
        }

        public IReadOnlyList<OperationEvent> Read(int limit) => Attempts;
        public int MarkInterrupted() => 0;
    }
}
