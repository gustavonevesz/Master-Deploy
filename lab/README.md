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

O relatório registra falhas de boot, de consulta de identidade e de execução. O disco protegido representa o cenário de seleção incorreta.

O comando `copy-swap` testa substituição de conteúdo em blocos no mesmo dispositivo virtual. Ele grava uma imagem sintética de 32 MiB, relê toda a unidade e verifica o SHA-256. Em seguida, inicia a segunda imagem. Após gravar o primeiro bloco de 1 MiB, o QEMU troca o disco USB virtual. O verificador exige que a segunda gravação pare e que o conteúdo parcial esperado exista apenas no disco original. Os discos protegido e substituto devem conservar os hashes iniciais.

```powershell
& .\artifacts\vm-lab\runner\MasterDeploy.StorageLab.exe copy-swap $qemu $iso $artifacts
```

## Instalar a imagem e conferir o boot na VM

O ensaio rápido `smoke` aplica o WinPE x64 do índice 1 de `sources/boot.wim` da ISO. Ele usa o mesmo particionamento, as verificações de destino e as ferramentas de boot do ensaio completo. O DISM também configura o caminho de inicialização da imagem WinPE para `X:\`. Depois de `boot`, a evidência esperada é o prompt do WinPE iniciado pelo disco virtual. [Instalação do WinPE em disco](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/winpe-install-on-a-hard-drive--flat-boot-or-non-ram) · [Configuração da raiz do WinPE com DISM](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism-windows-pe-servicing-command-line-options?view=windows-11)

Os ensaios `deploy` e `deploy-swap` criam um alvo QCOW2 descartável de 48 GiB. O WinPE lê os metadados do índice indicado na ISO montada somente para leitura, prepara duas partições NTFS em MBR e usa DISM, BCDBoot e Bootsect para a instalação em modo BIOS. As partições precisam apontar para o mesmo disco de laboratório. O ensaio de troca substitui a unidade virtual enquanto o DISM está ativo e verifica que a aplicação é interrompida. O relatório inclui o índice, o SHA-256 da ISO, as etapas, os códigos de saída e os hashes dos discos. A saída das ferramentas fica em `guest-stderr.log`. [Fluxo de aplicação de imagem do Windows](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/capture-and-apply-windows-using-a-single-wim?view=windows-11)

```powershell
$runner = '.\artifacts\vm-lab\runner\MasterDeploy.StorageLab.exe'
& $runner smoke $qemu $iso $artifacts
& $runner boot $qemu 'C:\caminho\para\a\pasta\do\ensaio-smoke'
$index = 4 # Windows 10 Pro na ISO usada no ensaio. Confirme o índice na sua mídia.
& $runner deploy $qemu $iso $artifacts $index
& $runner deploy-swap $qemu $iso $artifacts $index
& $runner boot $qemu 'C:\caminho\para\a\pasta\do\ensaio-deploy'
```

O modo `boot` carrega apenas o QCOW2 preparado e preserva o arquivo original com um snapshot temporário. Ele grava capturas em uma subpasta `boot-*` por até 15 minutos no ensaio rápido e até 30 minutos no ensaio completo. No ensaio completo, confirme a tela de configuração inicial do Windows em uma captura. Crie um arquivo vazio chamado `stop` na subpasta para encerrar a captura antes do limite. Em emulação por software, a aplicação da imagem completa pode levar mais de uma hora.

O cenário depende do isolamento da VM e de um substituto sem partições. A perda da identidade ou do vínculo dos volumes encerra o DISM e impede a etapa de boot. Windows 11, UEFI/GPT, recuperação e dispositivos físicos requerem ensaios próprios.

## Transferência de uma implantação aprovada

Com o executável de laboratório publicado, use clone com os argumentos QEMU, ISO do Windows 10, pasta de saída e pasta do ensaio deploy aprovado. O modo clone-swap recebe os mesmos argumentos e adiciona a troca USB depois da primeira gravação. Cada execução cria discos virtuais próprios e uma mídia de controle. O relatório indica bytes cobertos e comparação dos setores. Use boot na pasta do clone aprovado para iniciar somente o disco de destino. A forma de execução e os limites da prova constam da [avaliação de imagem intermediária](../docs/testing/intermediate-image.md).

O boot convencional usa TCG. O modo experimental boot-whpx usa um processador virtual e o acelerador WHPX quando disponível. Ambos iniciam o destino em snapshot, sem anexar a mídia de instalação nem os outros discos do ensaio.
