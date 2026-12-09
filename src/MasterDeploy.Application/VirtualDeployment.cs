using MasterDeploy.Domain;

namespace MasterDeploy.Application;

internal sealed class VirtualDeployment(DeploymentPlan plan)
{
    private PlannedPartition[] layout = [];
    private bool prepared;
    private bool formatted;
    private int? appliedImageIndex;
    private bool copiedSetup;
    private bool splitWim;
    private Firmware? configuredFirmware;
    private bool configuredRecovery;

    public void Execute(OperationStep step)
    {
        switch (step)
        {
            case OperationStep.Preparing:
                prepared = true;
                break;
            case OperationStep.Partitioning when prepared:
                layout = plan.Partitions.ToArray();
                break;
            case OperationStep.Formatting when layout.Length > 0:
                formatted = true;
                break;
            case OperationStep.ApplyingImage when formatted && plan.Mode == DeploymentMode.Direct:
                appliedImageIndex = plan.Image.Index;
                break;
            case OperationStep.CopyingSetup when formatted && plan.Mode == DeploymentMode.Installer:
                copiedSetup = true;
                splitWim = plan.SplitWim;
                break;
            case OperationStep.ConfiguringBoot when copiedSetup || appliedImageIndex is not null:
                configuredFirmware = plan.Firmware;
                break;
            case OperationStep.ConfiguringRecovery when plan.Mode == DeploymentMode.Direct && configuredFirmware is not null:
                configuredRecovery = layout.Any(partition => partition.Role == "Recuperação");
                break;
            case OperationStep.Verifying when Verify():
                break;
            default:
                throw new InvalidOperationException($"A etapa {step} não atende às condições do dispositivo simulado.");
        }
    }

    private bool Verify()
    {
        if (!formatted || configuredFirmware != plan.Firmware || !layout.SequenceEqual(plan.Partitions))
            return false;

        return plan.Mode == DeploymentMode.Direct
            ? appliedImageIndex == plan.Image.Index && configuredRecovery
            : copiedSetup && splitWim == plan.SplitWim;
    }
}
