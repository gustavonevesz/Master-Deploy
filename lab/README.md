# Laboratório isolado de armazenamento

O laboratório inicializa a ISO do Windows 10 em uma VM QEMU com WinPE, dois CDs virtuais somente leitura, três discos RAW descartáveis de teste e um disco virtual FAT para os relatórios. Um disco IDE representa o disco protegido. Um disco USB é o alvo inicial e outro USB entra no mesmo conector virtual após a remoção. A VM opera sem adaptador de rede e recebe somente os arquivos de imagem indicados pelo laboratório. A execução experimental usa somente imagens de arquivo e o executor próprio do laboratório.

O programa no convidado exige WinPE e os identificadores SMBIOS da VM de laboratório. Para gravar, verifica o número, a identificação de armazenamento, o barramento USB, a capacidade de 32 MiB e o número de série do alvo descartável. O protótipo verifica o mesmo handle que fará a gravação. O único conteúdo escrito é um marcador de teste. A identificação usada no laboratório se aplica apenas às imagens virtuais criadas pelo executor.

## Executar

É necessário ter o SDK .NET 10, uma distribuição x64 do QEMU para Windows e uma ISO x64 do Windows 10 que inicialize o WinPE. O módulo Hyper-V do hospedeiro não participa da execução. [QEMU para Windows](https://www.qemu.org/download/#windows) · [Emulação USB](https://www.qemu.org/docs/master/system/devices/usb.html)

No PowerShell, na raiz do repositório, informe os caminhos locais do QEMU e da ISO.

```powershell
dotnet publish lab/MasterDeploy.StorageLab -c Release -r win-x64 --self-contained true -o artifacts/vm-lab/runner
$iso = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Windows 10.iso'
$qemu = (Resolve-Path 'artifacts/vm-lab/tools/qemu-main/qemu-system-x86_64.exe').Path
$artifacts = (Resolve-Path 'artifacts/vm-lab').Path
& .\artifacts\vm-lab\runner\MasterDeploy.StorageLab.exe run $qemu $iso $artifacts
```

A execução pode levar alguns minutos com emulação por software. Ela usa uma pasta nova sob `artifacts/vm-lab`. O arquivo `relatorio.json` registra o resultado, as mensagens do convidado e os SHA-256 antes e depois. Os critérios são:

- O disco protegido conserva seu SHA-256 original e a tentativa de selecioná-lo é rejeitada.
- O alvo inicial recebe exatamente o marcador de teste.
- A VM remove a interface USB do alvo inicial e apresenta o substituto. O handle anterior e a tentativa de abrir o substituto com a identidade anterior são rejeitados.
- O substituto conserva seu SHA-256 original.

O relatório registra falhas de boot, de consulta de identidade e de execução. O disco protegido representa o cenário de seleção incorreta. A validação das partições de um Windows instalado, das ferramentas DISM e BCDBoot, de desligamento por remoção USB física e de todas as etapas de instalação exige ensaios adicionais.
