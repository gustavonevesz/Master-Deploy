# Manual inicial do técnico

## Preparar SSD

Na tela principal, conecte um SSD externo por USB. O Master Deploy seleciona automaticamente o único dispositivo elegível quando a seleção está vazia. Use **Atualizar** para consultar o inventário imediatamente. A detecção física é somente leitura.

Escolha **Windows 10.iso**, **Windows 11.iso** ou importe outra ISO. Os dois arquivos padrão são cadastrados automaticamente quando encontrados em Documentos. Para um arquivo com outro nome, indique o perfil Windows 10 ou 11 usado na simulação. Escolha **UEFI** ou **Legacy**. O perfil Windows 11 exige UEFI. **Criar em simulação** repete a pré-verificação e roda o plano em um disco sintético. A gravação física continua bloqueada.

Em **Opções avançadas**, é possível trocar a modalidade, injetar falha, verificar a estrutura básica da ISO e comparar o SHA-256 com uma referência. O catálogo preserva o caminho e a última inspeção em `%LOCALAPPDATA%\MasterDeploy\iso-library.sqlite`. O perfil de simulação usa estimativas fixas dos layouts. A leitura das edições da ISO e a validação de inicialização são estágios próprios.

## Relatório

Use **Baixar relatório JSON** para salvar um arquivo com inventário, partições, estado da última pré-verificação, ocorrências, falhas, opção de ISO e histórico simulado. O esquema 3 inclui os eventos recentes do armazenamento e todo o histórico simulado local. Em **Diagnóstico e histórico**, consulte o resumo ou faça uma pré-verificação manual. Revise os dados do dispositivo antes de compartilhar o arquivo.

## Distribuição portátil de desenvolvimento

```powershell
dotnet publish src/MasterDeploy.Desktop -c Release -r win-x64 --self-contained true -p:NuGetLockFilePath=obj/packages.publish.lock.json -o artifacts/win-x64
```

Copie a pasta publicada para um percurso local gravável para a equipe de distribuição e execute `MasterDeploy.Desktop.exe` sem elevação. Para atualizar a cópia portátil, encerre a aplicação antes de substituir a pasta do programa. Para removê-la, encerre e remova a pasta publicada. O histórico do perfil é separado dos binários. Preserve ou remova esse histórico conforme a política aplicável. A instalação protegida está descrita abaixo. Assinatura corporativa e desinstalação gerenciada permanecem pendentes.

## Pré-verificação do perfil Windows 10 Pro x64, Legacy BIOS/MBR

Selecione o SSD externo, a ISO e Legacy na tela principal e use **Pré-verificar implantação**. O aplicativo calcula o SHA-256 e lê a edição e o índice do WIM ou ESD. A leitura é feita diretamente no arquivo ISO e preserva as montagens existentes. O layout exibido no JSON prevê sistema NTFS ativo de 500 MiB, Windows NTFS e recuperação NTFS de 2 GiB. O layout é uma prévia em leitura.

O JSON reúne as evidências da consulta e o resultado da última pré-verificação física. O histórico da consulta é gravado em %LOCALAPPDATA%\MasterDeploy\PhysicalChecks. Cada tentativa recebe um identificador próprio. A análise usa a política USB existente, inclusive para SSD SATA conectado por ponte USB.

**Criar SSD** permanece desabilitado. Uma janela entre a checagem do volume e sua abertura por DiskPart ou pelo Bootsect ainda pode permitir a seleção de um substituto pelo número ou letra. Os parâmetros por caminho e identificador dos cmdlets de Storage são úteis, mas a documentação deles não estabelece que cada chamada retenha o mesmo objeto do kernel sob troca. O laboratório comprovou uma interrupção do DISM em uma topologia virtual controlada. A homologação da primeira escrita, da configuração Legacy e do boot físico até OOBE permanece pendente.

A opção **Revalidar com UAC** é uma pré-verificação elevada de leitura. Ela requer desktop e auxiliar sob a mesma versão em Arquivos de Programas, com arquivos e diretórios protegidos por ACL. O auxiliar verifica também o local da recuperação ativa via ReAgentC e recusa evidência inconclusiva. A versão instalada por usuário em LocalAppData oferece a pré-verificação comum. Elevação e boot físico exigem validações próprias.

Para gerar o pacote win-x64 a partir de uma árvore limpa, execute scripts/Publish-Desktop.ps1. A pasta da publicação contém o Desktop, o subdiretório Executor e build-manifest.json com versão, commit e hashes.

### Instalação protegida da revalidação administrativa

Execute scripts/Install-Desktop.ps1 com a pasta da publicação produzida por scripts/Publish-Desktop.ps1. O Windows pede autorização para instalar uma versão nova em Arquivos de Programas. O instalador fixa o SHA-256 do manifesto antes da elevação, confere o tamanho e o hash de cada arquivo em uma área protegida e move o pacote completo para a pasta da versão. Administradores e SYSTEM podem alterar a instalação, e usuários comuns têm leitura e execução.

Abra MasterDeploy.Desktop.exe da pasta instalada para testar **Revalidar com UAC**. O aplicativo confere os hashes e a lista de componentes do auxiliar antes de solicitar elevação. O auxiliar repete a verificação e aceita somente o pedido tipado de pré-verificação. A autorização do Windows para essa consulta não habilita a gravação. A integridade verificada é a do pacote local produzido pelo projeto. Assinatura de distribuição permanece pendente.

### Preparação pela interface e publicação

A publicação usa scripts/Publish-Desktop.ps1 com o parâmetro QemuDistribution apontando para a pasta local de uma distribuição Windows x64 do QEMU. A publicação inclui executável, bibliotecas, firmware, motor WinPE e manifesto. O aplicativo carrega os componentes do motor a partir da instalação e confere os hashes antes de usar o QEMU. A ISO local de Windows 10 é uma entrada do operador.

Na tela principal, selecione o SSD reconhecido, Windows 10 e Legacy. Use **Preparar imagem**. A identidade, a capacidade e a geometria do SSD são consultadas somente em leitura. A opção **Validar a cópia e o boot em outra VM** executa a cópia virtual e coleta capturas. A opção **Baixar relatório JSON** informa o diretório da execução, os relatórios e as capturas. Para comparar a própria mídia selecionada, confira a edição e o índice informados pelo programa.

O volume de trabalho é %LOCALAPPDATA%\MasterDeploy\ImageRuns. O espaço inicial exigido para cada cópia é o maior valor entre 16 GiB e três vezes o tamanho da ISO, com reserva adicional de 4 GiB. QCOW2 e o RAW exportado em NTFS usam alocação esparsa. A exportação cria o RAW vazio e com capacidade exata, compara os setores com a origem e calcula o SHA-256 antes de gerar o selo. O tamanho lógico corresponde ao SSD e difere do espaço ocupado. A validação em outra VM requer espaço para uma segunda imagem. A imagem aprovada permanece disponível após fechar o programa. Em uma nova execução, **Preparar imagem** reutiliza uma imagem verificada para a mesma ISO, edição, índice e geometria de setores. Com outra capacidade, ela adapta uma cópia virtual, mantendo o mestre em leitura. A adaptação reserva o espaço de dois arquivos de trabalho e termina se o NTFS não puder reduzir o suficiente. Uma imagem adaptada íntegra, da capacidade exata e vinculada ao mesmo mestre, pode ser usada em outra sessão sem abrir a VM de adaptação. O reaproveitamento com capacidade igual e sem clone dispensa orçamento de criação de disco. A validação com clone reserva espaço de uma cópia e mantém o mestre somente em leitura. Se houver uma imagem compatível e íntegra, a sessão registra o SHA-256 e pula o DISM. Se a verificação de um mestre elegível falhar e não houver outro válido, a operação informa a falha e encerra antes de abrir a VM de preparação.

O protocolo do auxiliar segue limitado à revalidação administrativa em leitura. O botão **Criar SSD** continua bloqueado. O instalador protegido é o mesmo script de verificação do manifesto, com suporte aos diretórios adicionais do motor. Utilize o local da publicação como origem e preserve a ISO separadamente.

## Instalação e armazenamento em outra estação — 0.1.21

Use Windows 10 a partir da build 19041 ou Windows 11 x64 em versão com suporte do fornecedor; o requisito mínimo técnico não substitui o ciclo de suporte. Copie a pasta completa da publicação aprovada e, no PowerShell de 64 bits aberto nela, execute `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install-Desktop.ps1`. Aceite o UAC e abra `MasterDeploy.Desktop.exe` na pasta da versão instalada em Program Files. Não é necessário SDK .NET, Visual Studio ou instalação manual do QEMU. A ISO continua sendo fornecida pelo operador. O pacote Estoque requer os direitos de uso e distribuição das aplicações incluídas. A qualificação de dependências e licenças para distribuição pública está pendente.

O cache padrão continua em `%LOCALAPPDATA%\MasterDeploy\ImageRuns`. Para escolher outra pasta, encerre o programa, crie uma pasta dedicada em um volume NTFS fixo de disco local protegido e crie `%LOCALAPPDATA%\MasterDeploy\settings.json` com este conteúdo de exemplo (substitua o caminho pela pasta real):

```json
{"ImageDirectory":"D:\\MasterDeployImages"}
```

Reabra o aplicativo. Ausência do arquivo ou valor `null` reativa o cache padrão. A pasta deve existir, sem redirecionamentos, e seu disco não pode ser o SSD USB de destino. O espaço é conferido antes da preparação virtual e exportação; o cache compatível existente continua sendo prioritário. WHPX é sondado automaticamente; TCG é usado quando a aceleração não funciona. Recomendam-se 8 GiB de RAM e dois ou mais processadores lógicos, especialmente para preparar uma imagem sem cache.

Para preservar o ambiente durante uma migração, encerre todas as operações e copie `%LOCALAPPDATA%\MasterDeploy` (SQLite, ajustes, diagnósticos), a pasta configurada de imagens e os arquivos de auditoria `PhysicalTransfers` da raiz protegida em Program Files com permissões administrativas adequadas. Preserve os diretórios de sessão, relatórios, imagens QCOW2, RAW esparsos e mapas/selos; use cópia que mantenha esparsidade NTFS e confira hashes. Arquive o histórico privilegiado sem sobrescrever registros existentes. Na nova estação instale a mesma versão, configure a nova pasta de imagens e reimporte as ISOs se seus caminhos mudaram. O cache fechado pode ser reutilizado após a validação original de seus selos. Não copie arquivos de bloqueio nem retome sessões interrompidas em outra máquina. A restauração completa automatizada ainda será homologada.
## Métricas de implantação — 0.1.22

O fluxo Criar SSD registra a inspeção da ISO, o modo de reaproveitamento do cache, a preparação virtual, exportação/geração do mapa, a solicitação elevada e o tempo total em `%LOCALAPPDATA%\MasterDeploy\PhysicalChecks\Transfers`. O ID corresponde ao diário privilegiado em `PhysicalTransfers` da raiz de instalação, que registra bytes lidos da origem, lacunas comprovadas, bytes gravados, limpeza de resíduos, flush e releitura. A validação integral de um RAW/mapa novo continua obrigatória; a próxima operação compatível pode reutilizar a prova histórica, mantendo a verificação de dados no arquivo aberto. Uma migração sem diário protegido exige a conferência integral inicial.
### Revisão da instalação operacional 0.1.22

O cabeçalho apresenta a versão e o tooltip informa a compilação. A referência de implantação é Windows 10 Pro x64 em Legacy/MBR ou UEFI/GPT, com perfil Windows básico ou Master Health Estoque quando seu pacote está incluído. Execute o instalador com -ReplaceExisting para atualizar uma revisão da mesma versão; o diretório anterior permanece protegido com nome .rollback-<versão>-<id> e pode ser restaurado por um administrador, mantendo a pasta de dados do usuário e o histórico privilegiado. Antes de atualizar, encerre o aplicativo e o auxiliar. Os atalhos operacionais devem indicar o executável da versão instalada em Program Files.
