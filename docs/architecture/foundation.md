# Arquitetura e contratos

## Requisitos permanentes de portabilidade e evolução

| Requisito | Implementação e lacunas auditadas |
| --- | --- |
| Independência da estação e identificação dinâmica | A aplicação deriva os caminhos de Program Files e LocalAppData, inventaria discos e volumes críticos e revalida a identidade nativa no handle. O inventário e a seleção de diagnóstico exibem todos os discos, incluindo SATA, NVMe e USB. A gravação permanece limitada a USB elegível, mantendo SATA/NVMe internos protegidos. Conexão externa SATA/NVMe direta exige qualificação própria. |
| Fabricantes, capacidades e adaptadores | A identidade nativa usa ATA/SAT ou propriedade nativa compatível, sem cadastro por marca, modelo ou série. A autorização exige identidade e geometria observáveis. Adaptadores sem prova suficiente são recusados. O perfil homologável atual utiliza setores 512/512. |
| Motor escalável | O cache vincula firmware, ISO, índice, capacidade e pacote. O layout Legacy pode ser ampliado ou reduzido em ambiente virtual. UEFI utiliza expansão de uma base menor, com reposicionamento da recuperação e validação GPT; redução GPT e geometrias adicionais permanecem pendentes. O mapa esparso usa alocação NTFS e mantém os zeros lógicos e os dados necessários. |
| Instalador autossuficiente | A publicação inclui runtime .NET, executor elevado, QEMU, manifesto e pacote de perfil. A instalação protegida e a ISO do Windows continuam dependências da estação. Falta ampliar a qualificação em outras estações Windows e formalizar a distribuição assinada. |
| Backup, restauração e migração | Cache, SQLite, configurações e relatórios persistem fora da pasta da versão instalada. Falta fluxo de exportação e restauração versionado que preserve selos, histórico, permissões e compatibilidade em outra estação. |
| Motor genérico e perfis | O contrato de implantação e o executor são compartilhados. O perfil Estoque usa pacote à parte com hash próprio e provisionamento no destino. A distribuição pública exige delimitar perfis corporativos, licenciamento, dados, assinatura e documentação. |

### Hospedeiro — candidata 0.1.21

A auditoria encontrou caminhos de execução derivados de `AppContext.BaseDirectory`, Program Files, SystemDirectory e LocalAppData; os caminhos de discos/arquivos de laboratório não participam da publicação. A instalação já era autocontida (`win-x64`) e o auxiliar validava hashes/ACL. Permaneciam fixos o subdiretório de imagens por perfil e a escolha WHPX baseada somente na presença da API.

`HostEnvironment` valida Windows x64 (build mínimo 19041), resolve o cache configurável em volume NTFS local protegido, informa build, núcleos lógicos e limite de memória do runtime, identifica a presença de WHPX e exige que o QEMU inicialize uma máquina pausada, sem mídia, pelo QMP. Se WHPX não estiver disponível ou falhar na sonda, tenta TCG. Falha dos dois encerra a preparação; uma falha posterior do guest continua sendo registrada pelo fluxo existente. A capacidade, geometria e identidade do destino permanecem independentes do hospedeiro. O volume da origem RAW e o mapa continuam protegidos por handles no executor elevado. As estimativas existentes de espaço para preparação e exportação são mantidas no volume efetivo, e o instalador verifica espaço antecipadamente.

O instalador acompanha os binários e mantém versões lado a lado; o runtime, QEMU e firmware fazem parte da publicação. Para distribuição fora do laboratório, é necessário comprovar a origem de cada dependência nativa, disponibilizar o código-fonte correspondente e avisos conforme suas licenças, conferir os direitos de redistribuição dos pacotes Estoque e a licença do Windows de destino. A publicação candidata não constitui essa aprovação. Referências: [QEMU/GPL](https://www.qemu.org/docs/master/about/license.html), [QEMU WHPX](https://www.qemu.org/docs/master/system/whpx.html), [Windows e .NET](https://learn.microsoft.com/en-us/dotnet/articles/core/windows-prerequisites).

A preparação para migração preserva nomes de sessões e imagens. A reutilização de um QCOW2 restaurado confere a localização relativa dentro da sessão, SHA-256 e relatório original; a linhagem da imagem adaptada continua vinculada ao hash da mestre. RAW/mapa/selos já eram reconhecidos pelo conteúdo. O catálogo SQLite conserva caminhos das ISOs, que devem ser reimportadas se mudarem de localização. Backup/restauração automatizados, migração do histórico privilegiado e instalador assinado permanecem entregas futuras. Consulte o manual do técnico.

As referências a dispositivos e caminhos reais nos relatórios de bancada são evidências de ensaio. O aplicativo distribuído resolve seus caminhos e dispositivos em execução. A homologação atual prioriza a implantação física UEFI Estoque; as lacunas de portabilidade permanecem no roadmap.

## Divisão de responsabilidades aprovada em 21/12/2026

| Aplicativo | Responsabilidade |
| --- | --- |
| Master Deploy | Implantação Legacy/UEFI com motor aprovado, preparação inicial offline do Windows, instalação local dos aplicativos básicos incluindo Chrome, hosts, usuários Admin/Master, papel de parede e fotos de conta. Reparo independente da identidade visual e preservação dos dados existentes. |
| Master Setup | Novo aplicativo independente para finalização do Help Desk após conexão à rede. Gerencia favoritos, abas iniciais, atualizações do Chrome e instalação do Microsoft Office mediante licença autorizada. Outros parâmetros individuais do computador serão definidos em seu próprio projeto. |
| Sentinela | Agente de inventário, monitoramento e gestão operacional em projeto independente, conforme seus contratos próprios. |

A empresa não utiliza extensões corporativas do Chrome. O Master Deploy não configura favoritos, abas nem extensões, não gerencia atualizações do navegador e não instala Office. Os instaladores básicos são disponibilizados offline. Os pacotes e imagens existentes permanecem selados com seus hashes históricos; o novo perfil será utilizado pelo fluxo normal quando uma implantação futura for solicitada. Nenhuma reconstrução de imagem é necessária para registrar esta decisão.

## ADR · Identificação de armazenamento 0.1.20

O seletor apresenta todos os discos enumerados, classificação, barramento e transporte USB quando a ancestralidade PnP confirma `USBSTOR` (BOT) ou `UASPStor` (UASP). A série e o UniqueId comunicados pelo Windows são pistas de localização, podendo descrever a ponte. Uma interface inequívoca permite pré-verificação mesmo com esses campos ausentes ou zerados; colisões de identificadores válidos, caminhos ou números continuam bloqueadas. A autorização de escrita exige identidade ATA/NVMe nativa no handle monitorado, geometria, volumes críticos e confirmação de uso único. O fluxo sintético conserva a política anterior.

As rotas SAT16, SAT12, propriedade ATA/NVMe e a nova consulta ATA pass-through `IDENTIFY DEVICE` são tentadas pela capacidade do driver. A rota nativa permanece fixa na sessão; não se usa VPD genérico da ponte como substituto de identidade. SATA/NVMe diretos ficam protegidos. USB/NVMe é condicionado à exposição da identidade nativa; controladores com múltiplos namespaces permanecem bloqueados até identificação inequívoca de namespace. O executor homologado usa 512/512 e alinhamento zero; 512e, 4Kn e capacidades fora do layout são detectadas e explicitamente classificadas como incompatíveis. Nenhuma alteração no algoritmo de clonagem, layout ou adaptação de capacidade. [Consulta de propriedades](https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ni-winioctl-ioctl_storage_query_property) · [ATA pass-through](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntddscsi/ni-ntddscsi-ioctl_ata_pass_through) · [NVMe](https://learn.microsoft.com/en-us/windows/win32/fileio/working-with-nvme-devices) · [Setores e alinhamento](https://learn.microsoft.com/en-us/windows/win32/fileio/file-buffering)

A escolha inicial é C# com .NET 10 LTS, WPF/MVVM, injeção por construtor e SQLite. A composição acontece em `App.OnStartup`. As camadas de domínio e aplicação podem ser compiladas sem WPF ou referências a APIs do Windows. O produto inicial é x64. Windows 10 e Windows 11 como imagens de destino serão validados separadamente. [Plataformas .NET no Windows](https://learn.microsoft.com/dotnet/core/install/windows)

```mermaid
flowchart LR
  UI["Desktop · WPF/MVVM"] --> W["Windows · inventário de leitura"]
  UI --> A["Application · simulação"]
  UI --> I["Infrastructure · histórico e hash"]
  W --> OS["Storage e CIM do Windows"]
  A --> D["Domain · política e planejamento"]
  I --> A
  I --> DB[(SQLite)]
```

## ADR 001 · Fronteiras de descoberta e simulação

A consulta real usa um script incorporado e fixo em PowerShell, iniciado por caminho do sistema. Combina `Get-Disk`, `Get-Partition`, `Win32_DiskDrive` e `Win32_PnPEntity`. A evidência física é exibida e exportável. A UI só cria planos no `SimulationEngine`, que recebe o tipo concreto `SimulatedInventory`. Esse inventário não aceita caminhos de arquivos nem encaminha chamadas de armazenamento ao sistema operacional. [MSFT_Disk](https://learn.microsoft.com/windows-hardware/drivers/storage/msft-disk), [MSFT_Partition](https://learn.microsoft.com/windows-hardware/drivers/storage/msft-partition)

## ADR 002 · Autorização vinculada a plano sintético

O motor emite um plano imutável com identidade composta, revisão, partições, imagem, modalidade, firmware e código aleatório. Identificação assistida tira duas amostras após o inventário inicial. Uma troca de composição, número, identidade ou partições invalida a autorização. A revisão e a identidade são examinadas sob o mesmo bloqueio das etapas sintéticas. O motor permite uma operação de cada vez e consome cada plano autorizado uma única vez.

Fluxo de simulação: capturar inventário → conectar destino → observar estabilidade → validar plano → confirmar código → persistir a autorização → revalidar cada etapa → verificar resultado → registrar conclusão, falha ou recuperação. Uma sessão interrompida é marcada ao reabrir. Cada nova execução exige plano e confirmação novos.

O botão **Criar em simulação** confirma a intenção de executar o ensaio escolhido. A UI repete o diagnóstico somente leitura do SSD e usa sua capacidade para criar um destino sintético com identidade própria. Ela gera um plano novo e usa seu código internamente para iniciar a simulação. O relatório JSON de esquema 3 conserva os campos de diagnóstico na raiz e adiciona as opções selecionadas e os eventos persistidos do histórico simulado.

## ADR 003 · Auditoria local

O SQLite armazena eventos de simulação com identificador, data UTC, estado, etapa e detalhe. Os valores usam parâmetros SQL. A migração inicial e seu número de versão são gravados na mesma transação. Para cada etapa, a gravação de auditoria precede o efeito simulado. A aplicação usa um arquivo bloqueado por perfil para serializar inicialização e recuperação do histórico. Cada operação tem um estado derivável do evento mais recente. O banco serve como histórico. A identidade do alvo deriva do inventário corrente.

## ADR 004 · Layouts

Os perfis UEFI e Legacy da simulação são distintos. O layout direto UEFI prevê EFI/FAT32, MSR, Windows e recuperação. Legacy prevê sistema ativo, Windows e recuperação. O perfil de instalador reserva espaço para os arquivos de instalação e marca a divisão WIM no cenário FAT32. O modelo inicial usa alinhamento de 1 MiB e limites conservadores. Setores, tamanho de WinRE, arquivos individuais, boot e compatibilidade com firmware e controladores exigem validação na integração futura. [UEFI/GPT](https://learn.microsoft.com/windows-hardware/manufacture/desktop/configure-uefigpt-based-hard-drive-partitions), [BIOS/MBR](https://learn.microsoft.com/windows-hardware/manufacture/desktop/configure-biosmbr-based-hard-drive-partitions), [Ferramentas de implantação](https://learn.microsoft.com/windows/deployment/windows-deployment-scenarios-and-tools)

## ADR 005 · Biblioteca ISO por caminho

As imagens permanecem nos locais de origem. Uma base SQLite versionada de catálogo guarda os caminhos e o resultado datado da última inspeção. A verificação abre a imagem somente para leitura, calcula o SHA-256 e consulta o sistema de arquivos UDF ou ISO 9660 com DiscUtils. São examinados cabeçalhos básicos de setup, WinPE e da imagem de instalação. Resultado anterior é uma observação histórica. A aplicação pede nova verificação ao detectar alteração de tamanho ou data de modificação. A prova de autenticidade exige uma referência oficial confiável. [Leitor UDF](https://www.nuget.org/packages/LTRData.DiscUtils.Udf/1.0.92) · [Mídia de instalação do Windows](https://learn.microsoft.com/windows-hardware/manufacture/desktop/install-windows-from-a-usb-flash-drive)

## ADR 006 · Validade da pré-verificação e eventos de disco

A pré-verificação registra o estado observado de um SSD e perde validade se a identidade, as partições ou as evidências de segurança mudarem. Uma falha de inventário invalida a evidência anterior. Notificações da interface de disco do Windows também invalidam o registro, mesmo entre inventários idênticos. O relatório de esquema 2 exporta a validade e até 40 eventos recentes da sessão. As notificações sinalizam mudanças de interfaces de disco, e as leituras de inventário detalham os discos USB detectados ou ausentes, quando a identidade pôde ser comparada. A pré-verificação é diagnóstica. A fronteira de gravação precisa de uma autorização própria vinculada ao dispositivo durante a execução. [Notificações de dispositivo do Windows](https://learn.microsoft.com/windows/win32/devio/registering-for-device-notification)

## ADR 007 · Ensaio de escrita em imagens descartáveis

O executável de laboratório roda fora do aplicativo desktop. Hospeda o WinPE em uma VM QEMU sem rede e apresenta somente imagens de arquivo, com a ISO de instalação em leitura. O convidado verifica os identificadores SMBIOS e WinPE, a identidade do disco de laboratório e o handle que grava um marcador. O hospedeiro troca a interface USB virtual e compara o SHA-256 integral das imagens. O relatório registra a evidência e as falhas. Este ensaio não libera a escrita pelo aplicativo desktop. [Laboratório de armazenamento](../../lab/README.md)

O ensaio de implantação em BIOS usa DiskPart para particionar o QCOW2 descartável, DISM para aplicar o Windows e BCDBoot e Bootsect para configurar o boot. O WinPE verifica as extensões físicas dos volumes antes das etapas de gravação e durante o DISM. O QEMU controla a troca virtual e apresenta um substituto sem volumes. O boot independente usa apenas o alvo preparado, em snapshot, e a conferência é visual. O contrato do executor físico continua dependendo de um vínculo de escrita verificável durante toda a chamada da ferramenta. [Laboratório de armazenamento](../../lab/README.md)

O ensaio `copy-swap` testa uma forma de manter a identidade do destino durante a gravação. A imagem tem origem em mídia virtual de leitura e cada bloco é escrito pela mesma referência de dispositivo, com revalidação dentro do convidado. O ensaio grava e relê a primeira imagem, inicia a segunda e substitui a unidade USB virtual após o primeiro bloco. Os hashes confirmam quais blocos chegaram ao destino original e preservam a evidência dos outros discos. O ensaio usa imagens sintéticas pequenas e deixa pendentes a preparação dos volumes físicos, o serviço privilegiado e a instalação completa da imagem do Windows. [Laboratório de armazenamento](../../lab/README.md)

Para validar o fluxo em menos tempo, o ensaio rápido usa a imagem WinPE da própria ISO. Seu resultado registra a preparação e a inicialização do ambiente de pré-instalação. A instalação do Windows completo tem um ensaio próprio. [Instalação do WinPE em disco](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/winpe-install-on-a-hard-drive--flat-boot-or-non-ram)

## Contratos para operações físicas

O relatório de diagnóstico resolve, em modo de leitura, os volumes do executável, dos dados locais, dos temporários e da ISO selecionada. Ele também abre a interface PnP do SSD selecionado para comparar o número informado pelo kernel com o inventário. Registra os discos físicos associados ou a falha de identificação, sem exportar os caminhos completos. O resultado é diagnóstico da sessão. O auxiliar privilegiado precisará recolher evidência própria na fronteira de gravação. [Número de dispositivo do Windows](https://learn.microsoft.com/windows/win32/api/winioctl/ni-winioctl-ioctl_storage_get_device_number)

O campo `TargetProtectionIssues` registra mudanças de partição, divergência entre a interface e o inventário e volumes críticos localizados no SSD selecionado ou sem mapeamento confiável. Uma lista vazia indica consistência das informações observadas na leitura.

O campo `TargetVolumes` cruza as partições do alvo com suas extensões físicas, inclusive volumes sem letra de unidade. Cada consulta abre o volume pelo identificador GUID e compara disco, offset e extensão com o inventário. As divergências são registradas por partição. O auxiliar físico precisará refazer o vínculo e obter o acesso exclusivo aos volumes que estiverem em uso antes de escrever. [Extensões do volume](https://learn.microsoft.com/windows/win32/api/winioctl/ni-winioctl-ioctl_volume_get_volume_disk_extents)

A fronteira futura terá UI sem elevação e processo auxiliar isolado, elevado pelo UAC somente para comandos definidos pela aplicação. O auxiliar autentica o par, valida sessão, vincula autorização descartável ao plano e mapeia caminhos críticos e volumes à topologia física corrente. O contrato deve levar identidade composta, revisão de evidências, identificadores de volume e a identidade da ISO. Erros, cancelamento e alterações de topologia invalidam a sessão. A proposta depende de prova de que cada ferramenta escreve no destino fixado mesmo sob substituição do disco durante a chamada. [Mapeamento de extensões de volume](https://learn.microsoft.com/windows/win32/api/winioctl/ni-winioctl-ioctl_volume_get_volume_disk_extents)

Após a homologação física, o clique em **Criar** no fluxo de gravação autorizará a substituição das partições do SSD externo escolhido para aquela operação. A interface deve indicar o destino e o efeito antes do clique. A autorização será consumida uma vez pelo auxiliar e uma mudança de identidade exigirá uma nova ação **Criar**. O UAC controla a elevação do auxiliar.

## ADR 008 · Primeira pré-verificação do perfil físico

O desktop analisa a ISO diretamente em leitura. O XML da imagem vincula o índice à edição Professional, arquitetura x64 e versão Windows 10. O SHA-256 identifica o arquivo selecionado e é conferido pelo auxiliar para detectar troca entre processos. O auxiliar aceita uma solicitação tipada por sessão de cinco minutos, com canal local limitado ao SID do usuário e conferência dos PIDs em ambas as pontas. O pacote mantém o auxiliar separado e a elevação exige instalação com ACL administrativa em Arquivos de Programas.

O protocolo desta entrega tem como único efeito privilegiado a leitura de evidências. Continua faltando um vínculo comprovável para escrita durante todas as chamadas externas, incluindo a atualização de código de boot MBR. A implantação física segue bloqueada sem atalho por número ou letra. O laboratório QEMU permanece a evidência de aplicação e boot parcial em ambiente isolado. A autorização que futuramente precederá a exclusão de partições é distinta da solicitação temporária de pré-verificação.

## ADR 009 · Imagem intermediária como arquitetura de implantação

O perfil de entrega é Windows 10 Pro x64 em Legacy BIOS/MBR, para unidades externas que o Windows identifica por USB. O desktop confere a seleção em leitura, cruza inventário e geometria retornada pela interface física e verifica a edição e o SHA-256 da ISO. O primeiro perfil aceita 512 bytes lógicos e físicos alinhados. Outras geometrias são recusadas.

O motor empacotado usa um processo não elevado e um convidado WinPE no QEMU, sem rede ou encaminhamento de discos. O convidado recebe a ISO em leitura e discos que são exclusivamente arquivos do diretório da sessão. O plano reserva 500 MiB NTFS ativos, a partição Windows NTFS dimensionada para o destino e 2 GiB de recuperação. DISM, DiskPart, BCDBoot, Bootsect e ReAgentC operam nesse convidado. O motor valida o MBR e registra o SHA-256 da imagem QCOW2 autônoma, capacidade e origem. WinRE é tentado e a indisponibilidade fica no registro separado da confirmação de boot.

O desktop acompanha eventos do convidado e mantém um registro de sessão. A opção de validar a cópia executa a transferência para um segundo disco descartável, compara os setores e observa o boot do clone sem ISO em snapshot. Capturas deixam o aceite de OOBE verificável. Cancelamento normal avisa o motor e encerra a VM. Um Job Object encerra a árvore de processos se o desktop fechar. Na reabertura, a sessão interrompida é registrada e os arquivos incompletos conhecidos são limpos. Imagens verificadas e relatórios são preservados.

Em nova preparação, o desktop procura uma imagem mestre nas sessões persistentes do mesmo perfil. Uma candidata deve pertencer à sessão que a produziu e ter relatório Legacy aprovado, layout validado, o mesmo índice e SHA-256 da ISO. O perfil admite apenas setores lógicos e físicos 512/512 com alinhamento zero, independentemente do fabricante e da capacidade. O motor confere o cabeçalho QCOW2 autônomo e recalcula o SHA-256 do arquivo. O mestre fica marcado somente para leitura, com arquivo e relatório abertos sem compartilhamento de escrita ou exclusão durante a reutilização. A sessão nova registra o caminho e o hash e mantém seus arquivos derivados separados. O atributo protege contra alterações acidentais. A validação usa os registros do perfil local e preserva a fronteira de confiança já definida no modelo de ameaças.

Quando a capacidade é diferente, o motor usa o QCOW2 mestre como backing de leitura de um overlay descartável. O WinPE monta apenas os volumes virtuais autorizados. Salva o WinRE, remove a partição de recuperação do overlay, ajusta a partição e o NTFS Windows conforme o plano em MiB, recria a recuperação no final e reconfigura boot BIOS e WinRE. A capacidade lógica do overlay nunca é menor que a do mestre durante o ajuste. O host só corta o contêiner depois de conferir o MBR e publica um QCOW2 autônomo após comparação integral de setores e revalidação do hash do mestre. A redução depende do espaço usado e do limite de redução que o NTFS consegue atender. A adaptação recusa falhas sem iniciar o DISM novamente. Uma sessão posterior pode reutilizar a imagem derivada para a mesma capacidade e geometria. O catálogo confirma a linhagem, o layout e o SHA-256 da derivação e continua vinculando o perfil à imagem mestre original.

Um mestre lógico menor reduz a necessidade de encolher o NTFS em destinos comuns. O tamanho alocado de um QCOW2 esparso mede espaço em armazenamento e não define o tamanho mínimo da partição Windows. O primeiro mestre aprovado de um perfil pode ser reutilizado mesmo quando tem uma capacidade lógica maior. A adaptação faz apenas uma imagem derivada do layout necessário e usa a mesma regra para unidades de qualquer marca.

A fronteira física continua desabilitada. O motor pode materializar os setores em RAW esparso e validar sua equivalência ao QCOW2 antes de registrar um selo RAW. O adaptador físico em desenvolvimento tem barreira antes de obter um handle de escrita. Seu contrato revalida geometria e identidade no handle, mapeia e bloqueia volumes com exclusividade, desmonta mantendo os locks, escreve todos os setores, confirma persistência e relê para comparar o resultado. A falha encerra a operação, sem selecionar ou reabrir outro disco. A autorização explícita, a vinculação do selo ao plano privilegiado e a homologação em hardware real antecedem a ativação dessa rota.

## ADR 010 · Estratégias de clonagem e sanitização

A interface seleciona clonagem integral ou inteligente antes do UAC. O desafio associa o SHA-256 do mapa, quando presente, ao selo RAW, à geometria e à identidade nativa do SSD. O auxiliar valida o mapa contra o RAW aberto em leitura, com hash integral e conferência de todas as faixas omitidas. A sessão física comum mantém um único handle, exclusão global, bloqueio dos volumes, diário durável e invalidação definitiva após divergência ou perda de conexão.

A clonagem inteligente preserva a igualdade lógica com o RAW e evita escrever janelas que já retornam zero. O mapa esparso não classifica clusters livres do NTFS. A evolução para uma garantia apenas funcional exige evidência do bitmap do volume offline e tratamento explícito dos resíduos. A clonagem integral escreve a capacidade lógica completa. Sanitização tem política, autorização e prova independentes dos dois modos. A homologação física continua sujeita a autorização própria. [Qualificação e plano de bancada](../testing/sparse-clone-0.1.16.md)

### Validação e desempenho — 0.1.22

Antes de habilitar escrita inteligente, o executor confronta o SHA-256 da origem RAW, o SHA-256 do mapa exato e a geometria com uma prova integral anterior em diário protegido (ACL e proprietário administrativos, arquivo sem redirecionamento). A prova nova é registrada explicitamente depois da validação integral; a prova histórica exige a sequência de validação integral, bloqueio e intenção, conclusão com flush e verificação. O helper revalida o mapa atual, todos os blocos por SHA-256 e todas as lacunas por leitura ou pela consulta NTFS `FSCTL_QUERY_ALLOCATED_RANGES` no handle aberto sem compartilhamento de escrita. Assim a equivalência com o SHA-256 integral anterior permanece verificável sem recalcular o hash de todos os zeros. Evidência ausente, divergente ou inconclusiva exige conferência integral. Uma sessão otimizada nunca emite nova prova integral. [Semântica de extensões alocadas](https://learn.microsoft.com/windows/win32/api/winioctl/ni-winioctl-fsctl_query_allocated_ranges).

O mestre UEFI Estoque passa a aproveitar a base básica compacta quando disponível, aplicando o perfil antes da expansão para a capacidade maior. A origem permanece protegida e os selos vinculam capacidade, firmware, ISO, edição e pacote. A transferência física conserva a mesma sessão, autorização, bloco de 4 MiB, uma fila, inspeção/limpeza das lacunas e verificação após flush. O relatório do desktop e o diário privilegiado compartilham o ID da operação para correlacionar os tempos de preparo, cache, autorização, validação, gravação e releitura. Métricas em [Qualificação](../testing/qualification.md).