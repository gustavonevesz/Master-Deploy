using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using MasterDeploy.Infrastructure;
using Microsoft.Win32;

namespace MasterDeploy.Desktop;

public sealed class IsoLibraryViewModel : INotifyPropertyChanged
{
    private readonly IsoLibrary library;
    private readonly CancellationToken lifetime;
    private bool busy;
    private CancellationTokenSource? verification;

    public IsoLibraryViewModel(IsoLibrary library, CancellationToken lifetime)
    {
        this.library = library;
        this.lifetime = lifetime;
        Import = new ActionCommand(ImportAsync, () => !busy);
        Verify = new ActionCommand(VerifyAsync, () => !busy && Selected is { Available: true });
        Cancel = new ActionCommand(() => verification?.Cancel(), () => verification is not null && !verification.IsCancellationRequested);
    }

    public IReadOnlyList<IsoLibraryRow> Rows { get; private set; } = [];

    public IsoLibraryRow? Selected
    {
        get => field;
        set
        {
            if (field == value)
                return;

            if (!string.Equals(field?.Entry.Path, value?.Entry.Path, StringComparison.OrdinalIgnoreCase))
            {
                ExpectedHash = "";
                SetStatus("");
            }

            field = value;
            Result = Describe(value);
            Changed();
            Changed(nameof(SelectedPath));
            Changed(nameof(Result));
            Changed(nameof(WindowsVersion));
            Changed(nameof(RequiresWindowsProfile));
            Changed(nameof(FirmwareHint));
        }
    }

    public int[] WindowsProfiles { get; } = [10, 11];
    private int importedProfile = 11;
    private int? NamedVersion => Selected?.Name.ToUpperInvariant() switch
    {
        "WINDOWS 10.ISO" => 10,
        "WINDOWS 11.ISO" => 11,
        _ => null
    };
    public bool RequiresWindowsProfile => Selected is not null && NamedVersion is null;
    public int WindowsVersion
    {
        get => NamedVersion ?? importedProfile;
        set
        {
            importedProfile = value;
            Changed();
            Changed(nameof(FirmwareHint));
        }
    }
    public string FirmwareHint => WindowsVersion == 11 ? "O perfil do Windows 11 usa UEFI." : "";

    public string SelectedPath => Selected?.Entry.Path ?? "Selecione uma imagem na biblioteca.";
    public string ExpectedHash
    {
        get => field;
        set
        {
            if (field == value)
                return;

            field = value;
            Changed();
            if (!busy)
                SetStatus("");
        }
    } = "";
    public string Result { get; private set; } = "";
    public string Status { get; private set; } = "";
    public bool IsBusy => busy;
    public bool CanSelect => !busy;
    public ICommand Import { get; }
    public ICommand Verify { get; }
    public ICommand Cancel { get; }
    public event PropertyChangedEventHandler? PropertyChanged;

    public Task LoadAsync() => WithBusyAsync(async () =>
    {
        await Task.Run(() => library.DiscoverDocuments(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)), lifetime);
        await ReloadAsync();
    });

    private async Task ImportAsync()
    {
        var dialog = new OpenFileDialog { Filter = "Imagens ISO|*.iso", CheckFileExists = true };
        if (dialog.ShowDialog() != true)
            return;

        await WithBusyAsync(async () =>
        {
            var selectedPath = await Task.Run(() => library.Import(dialog.FileName), lifetime);
            await ReloadAsync(selectedPath);
            SetStatus("Imagem disponível na biblioteca.");
        });
    }

    private async Task VerifyAsync()
    {
        if (Selected is not { } row)
            return;

        var reference = ExpectedHash;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        verification = cancellation;
        try
        {
            await WithBusyAsync(async () =>
            {
                SetStatus($"Lendo {row.Name} e calculando SHA-256…");
                var result = await Task.Run(
                    () => IsoInspector.VerifyAsync(row.Entry.Path, reference, cancellation.Token), cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                verification = null;
                CommandManager.InvalidateRequerySuggested();
                await Task.Run(() => library.SaveInspection(row.Entry.Path, result.Inspection), cancellation.Token);
                await ReloadAsync(row.Entry.Path);

                SetStatus(result.MatchesReference switch
                {
                    true => "O SHA-256 coincide com a referência informada.",
                    false => "O SHA-256 diverge da referência informada.",
                    null => "Verificação registrada. Use uma referência confiável para comparar o SHA-256."
                });
            });
        }
        finally
        {
            verification = null;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task ReloadAsync(string? preferredPath = null)
    {
        var selection = preferredPath ?? Selected?.Entry.Path;
        Rows = await Task.Run(() => library.ReadAll().Select(IsoLibraryRow.Read).ToArray(), lifetime);
        var selectedRow = Rows.FirstOrDefault(row => string.Equals(row.Entry.Path, selection, StringComparison.OrdinalIgnoreCase))
            ?? Rows.FirstOrDefault();
        var reference = string.Equals(Selected?.Entry.Path, selectedRow?.Entry.Path, StringComparison.OrdinalIgnoreCase)
            ? ExpectedHash : null;
        Changed(nameof(Rows));
        Selected = selectedRow;
        if (reference is not null)
            ExpectedHash = reference;
    }

    private async Task WithBusyAsync(Func<Task> operation)
    {
        busy = true;
        Changed(nameof(IsBusy));
        Changed(nameof(CanSelect));
        SetStatus("");
        try
        {
            await operation();
        }
        catch (OperationCanceledException)
        {
            if (!lifetime.IsCancellationRequested)
                SetStatus("Verificação cancelada.");
        }
        catch (Exception error)
        {
            SetStatus(error.Message);
        }
        finally
        {
            busy = false;
            Changed(nameof(IsBusy));
            Changed(nameof(CanSelect));
        }
    }

    private void SetStatus(string message)
    {
        Status = message;
        Changed(nameof(Status));
    }

    private void Changed([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        CommandManager.InvalidateRequerySuggested();
    }

    private static string Describe(IsoLibraryRow? row)
    {
        if (row is null)
            return "";
        if (!row.Available)
            return "O arquivo está indisponível no caminho cadastrado. Importe a ISO do novo local se ela foi movida.";
        if (row.Entry.LastInspection is not { } details)
            return "Use Verificar imagem para conferir a estrutura básica e calcular o SHA-256.";
        if (!row.InspectionCurrent)
            return "O tamanho ou a data de modificação mudou. Verifique a imagem novamente.";

        var finding = details.StructureIssue ?? $"Estrutura básica de instalação encontrada em {details.FileSystem}. Imagem: {details.InstallImage}.";
        return $"{finding}\nÚltima leitura: {details.CheckedAt.ToLocalTime():g}\nSHA-256: {details.Sha256}";
    }
}

public sealed record IsoLibraryRow(IsoLibraryEntry Entry, long? Bytes, bool InspectionCurrent)
{
    public string Name => Path.GetFileName(Entry.Path);
    public bool Available => Bytes.HasValue;
    public string Size => Bytes is { } bytes ? $"{bytes / (double)(1L << 30):N2} GiB" : "—";

    public string Status => (Available, Entry.LastInspection, InspectionCurrent) switch
    {
        (false, _, _) => "Arquivo indisponível",
        (_, null, _) => "A verificar",
        (_, _, false) => "Arquivo alterado",
        (_, { StructureIssue: not null }, _) => "Revisar estrutura",
        _ => "Estrutura reconhecida"
    };

    internal static IsoLibraryRow Read(IsoLibraryEntry entry)
    {
        var file = new FileInfo(entry.Path);
        if (!file.Exists)
            return new IsoLibraryRow(entry, null, false);

        try
        {
            var bytes = file.Length;
            return new IsoLibraryRow(entry, bytes, entry.LastInspection is { } check &&
                check.Bytes == bytes && check.ModifiedUtcTicks == file.LastWriteTimeUtc.Ticks);
        }
        catch (IOException)
        {
            return new IsoLibraryRow(entry, null, false);
        }
        catch (UnauthorizedAccessException)
        {
            return new IsoLibraryRow(entry, null, false);
        }
    }
}
