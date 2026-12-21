# Master Health Estoque

O perfil usa Windows 10 x64 generalizado. A configuração de patrimônio, endereço IP, e-mail, Nextcloud e MicroSIP é individual e ocorre depois que o SSD é instalado no computador de destino. Use os instaladores oficiais aprovados pela TI para Windows 10 x64 e as licenças autorizadas. Ativação, acesso remoto não supervisionado e Sentinela ficam fora desta etapa.

## Configuração do destino

- Criar a conta local `Admin` no grupo Administradores e a conta `Master` no grupo Usuários. O técnico define senhas individuais no destino. O pacote e os registros não armazenam senhas.
- Adicionar `10.0.0.97 masterhealth.cloudnexcore.com.br` ao arquivo hosts do Windows de destino. Preservar entradas e aliases de outros nomes e manter exatamente um mapeamento para o nome do Nexcore.
- Instalar Google Chrome e configurar as associações HTTP, HTTPS, HTML e HTM para os novos perfis. Em perfis que já escolheram navegador, usar a tela de aplicativos padrão do Windows para confirmação do usuário.
- Manter a barra de favoritos do Chrome visível. Aplicar os favoritos na ordem da tabela e iniciar com Clínica nas Nuvens e WeTalkie.
- Usar a identidade visual verde naval. Aplicar o papel de parede definitivo quando disponibilizado, com restrição de troca somente na conta Master. Até lá, usar fundo sólido provisório e preservar a liberdade do Admin.

| Ordem | Favorito | URL |
| --- | --- | --- |
| 1 | Suporte Master | https://apps.clickpontonet.com.br/suportemaster/admin/admin_main.php |
| 2 | Ouvidoria | https://apps.clickpontonet.com.br/ouvidoriamaster/admin/ |
| 3 | Ocorrências | https://apps.clickpontonet.com.br/ocorrenciasmaster/admin/ |
| 4 | Clínica nas Nuvens | https://app.clinicanasnuvens.com.br/ |
| 5 | WeTalkie | https://admin.wetalkie.net/login.jsf |
| 6 | WhatsApp Web | https://web.whatsapp.com/ |
| 7 | Nexcore | https://masterhealth.cloudnexcore.com.br/login |

## Aplicativos

Google Chrome, Nextcloud Desktop, Mozilla Thunderbird, WinRAR, MicroSIP, AnyDesk, TeamViewer, Flameshot, Audacity, LibreOffice e Mozilla Firefox fazem parte do perfil. O Microsoft Office é um módulo opcional até a TI definir a edição e o pacote autorizado. O papel de parede definitivo também pode ser fornecido depois. Esses dois itens têm estado próprio no relatório.

Para os MSI aprovados, a referência é instalação sem reinício automático. A TI valida os parâmetros e o hash para cada versão de instalador EXE. O Office Deployment Tool recebe o XML aprovado pela TI. Para AnyDesk e TeamViewer, instalar somente o cliente aprovado e deixar configuração de acesso para atendimento supervisionado. [Opções padrão do Windows Installer](https://learn.microsoft.com/en-us/windows/desktop/msi/standard-installer-command-line-options) · [Office Deployment Tool](https://learn.microsoft.com/en-us/deployoffice/overview-office-deployment-tool) · [Instalação do Chrome Enterprise](https://support.google.com/chrome/a/answer/7650247) · [AnyDesk CLI](https://support.anydesk.com/command-line-interface-for-windows) · [Instalação empresarial do TeamViewer](https://www.teamviewer.com/en-us/global/support/knowledge-base/teamviewer-remote/deployment/mass-deployment-user-guide/deploy-teamviewer-host-or-full-client-9-10/)

## Provisionamento no Windows de destino

Em **Criar SSD**, selecione o destino, a ISO, Legacy/MBR ou UEFI/GPT e **Master Health Estoque**. O motor inclui o pacote da TI no Windows virtual, sela a imagem com o SHA-256 do pacote e usa o gravador físico existente. Quando há uma imagem básica compatível de capacidade exata, o motor inclui o pacote em uma cópia virtual e mantém o original intacto. A seleção do mesmo firmware, mídia, índice, capacidade e pacote reaproveita os artefatos Estoque já selados.

No destino, inicialize pelo SSD e conclua o OOBE usando uma conta administrativa distinta de Master. Pode usar `Admin` como conta inicial. O primeiro login executa o provisionamento local e pede somente as senhas individuais das contas ainda ausentes. O primeiro login de Master instala o MicroSIP sob a conta padrão. Em caso de reinício pendente ou falha, entre novamente pela conta inicial para retomar usando os resultados já registrados. As associações do Chrome são importadas antes do primeiro login de Master e se aplicam a novos perfis. Para uma conta que já escolheu o navegador, use Aplicativos padrão no Windows. [Comandos de primeiro logon do Windows](https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/unattend/microsoft-windows-shell-setup-firstlogoncommands-synchronouscommand) · [Associações padrão do Windows](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism-default-application-association-servicing-command-line-options)

### Preparação do pacote pela TI

Na publicação, informe `-StockCatalog` e, se disponível, `-StockWallpaper` a `scripts/Publish-Desktop.ps1`. O catálogo e os binários ficam fora do Git. Use o MSI oficial/licenciado do cliente AnyDesk e o MSI do TeamViewer Full da conta corporativa. O instalador WinRAR precisa ser oficial, assinado e acompanhado da licença comercial autorizada. O pacote fica disponível offline no Windows de destino. O fluxo aplica as opções silenciosas do cliente, sem credenciais ou atribuição de acesso remoto. [AnyDesk CLI](https://support.anydesk.com/command-line-interface-for-windows) · [TeamViewer MSI](https://www.teamviewer.com/en/global/support/knowledge-base/teamviewer-remote/deployment/mass-deployment-user-guide/download-the-msi-installer-7-10/) · [WinRAR](https://www.rarlab.com/download.htm)

O catálogo JSON da TI e os instaladores precisam estar no mesmo diretório confiável, com gravação restrita à TI. O catálogo é a aprovação dos arquivos, parâmetros e licenças. O script compara o SHA-256 e disponibiliza uma prévia de pacotes aprovados e pendentes. Um catálogo parcial permite provisionar e validar os itens disponíveis.

| Campo | Conteúdo |
| --- | --- |
| `id` | `Chrome`, `Nextcloud`, `Thunderbird`, `Office`, `WinRAR`, `MicroSIP`, `AnyDesk`, `TeamViewer`, `Flameshot`, `Audacity`, `LibreOffice` ou `Firefox` |
| `file` | Nome do MSI ou EXE oficial, sem componentes de diretório |
| `sha256` | SHA-256 aprovado do instalador |
| `arguments` | Parâmetros silenciosos para o EXE, verificados para a versão exata. Os MSI usam `/qn /norestart` |
| `configuration` e `configurationSha256` | Nome e SHA-256 do XML da TI, exigidos somente na integração opcional do Office Deployment Tool |

Exemplos para diagnóstico pela TI no destino:

```powershell
.\Invoke-MasterHealthStock.ps1 -InstallerManifest .\catalogo.json
.\Invoke-MasterHealthStock.ps1 -InstallerManifest .\catalogo.json -TargetComputer 'NOME-DO-DESTINO' -Apply -Confirm
```

O segundo comando é executado em Windows PowerShell x64 elevado no computador de destino. O técnico pode informar `-Wallpaper` com JPG ou BMP aprovado. O perfil aplica fundo verde naval provisório quando ainda não há imagem e registra resultados dos instaladores em `%ProgramFiles%\Master Health Estoque\install-results.json`. Os instaladores também podem indicar reinicialização pendente. O catálogo fica fora do repositório de distribuição.

O instalador do MicroSIP registra o programa no perfil que o executa. Use o catálogo aprovado em um PowerShell x64 aberto pela conta local Master, com acesso de leitura aos arquivos e sem elevação. A configuração da conta SIP continua individual.

```powershell
.\Invoke-MasterHealthStock.ps1 -InstallerManifest .\catalogo.json -TargetComputer 'NOME-DO-DESTINO' -InstallMicroSip -Apply -Confirm
```

Use os distribuidores oficiais para os pacotes livres e valide a versão escolhida em Windows 10 x64. A TI fornece os pacotes licenciados e as opções de instalação das versões EXE aprovadas. [Nextcloud Desktop](https://download.nextcloud.com/desktop/releases/Windows/) · [Thunderbird](https://www.thunderbird.net/en-US/thunderbird/all/) · [Firefox MSI](https://support.mozilla.org/en-US/kb/deploy-firefox-msi-installers) · [Flameshot](https://flameshot.org/docs/installation/installation-windows/) · [Audacity](https://www.audacityteam.org/download/windows/) · [LibreOffice](https://www.libreoffice.org/download/) · [MicroSIP](https://www.microsip.org/downloads) · [WinRAR](https://www.rarlab.com/download.htm)

## Qualificação inicial

Em 17/12/2026, a VM isolada com Windows 10 Pro x64 recebeu o Chrome Enterprise e o provisionador importou as associações do Chrome. Nextcloud Desktop, Thunderbird, Flameshot, Audacity, LibreOffice e Firefox retornaram código 0 na instalação silenciosa sem solicitar reinicialização. Os instaladores tinham assinatura Authenticode válida. A captura `artifacts/uefi-qualification/stock-lab/screen-090953.png` registra os seis códigos. Um erro da asserção do próprio ensaio interpretou uma coleção de valores nulos como falha. A verificação posterior de configuração usa uma asserção corrigida.

Em `artifacts/uefi-qualification/stock-lab/screen-091200.png`, a releitura confirmou o mapeamento único do Nexcore, o Chrome como padrão do Windows para HTTP, HTTPS, HTM e HTML, sete favoritos, as duas abas, o grupo de cada conta e a política de fundo no perfil Master. O MicroSIP 3.23.11 voltou a retornar código 0 sob a conta padrão Master, sem elevação, e registrou-se no próprio HKCU. A evidência está em `screen-091540.png` no mesmo diretório. Os oito instaladores e seus hashes constam no catálogo local de laboratório `catalogo-laboratorio.json`.

Os testes em Windows PowerShell 5.1 também exercitam a preservação do hosts, a execução com catálogo parcial ou vazio, a rejeição de caminho e hash divergentes, o XML opcional do Office e a rejeição de um nome de destino diferente.

A homologação dos clientes comerciais depende dos pacotes e licenças aprovados para WinRAR, AnyDesk e TeamViewer. O Office e o arquivo de papel de parede definitivo permanecem opcionais.

## Integração ao Criar SSD

A rodada virtual UEFI de 48 GiB adicionou o pacote de laboratório a um overlay do Windows básico existente. O convidado registrou `DEPLOY:stock-staged` e `DEPLOY:prepared`, sem etapa de aplicação do DISM. O motor consolidou o QCOW2, comparou o conteúdo do overlay e confirmou o layout GPT. Os discos virtuais de controle conservaram seus hashes. O intervalo registrado, contado do início da VM de preparação à aprovação do layout, foi 19 min 13 s. [Relatório do ensaio](../../artifacts/uefi-qualification/integrated-stock/run-20261217-122749-926676012f0549db92ad6d31846277f3/relatorio.json)

O contrato de cache e do selo foi exercitado com 161 testes aprovados. A regressão distingue o RAW básico, o RAW Estoque e o RAW de outro pacote. A rodada física consolidada está no [roteiro de homologação](../testing/qualification.md#ensaio-consolidado--uefi-e-master-health-estoque).

O RAW esparso de 51.539.607.552 bytes foi comparado com o QCOW2, validado como GPT e selado com o pacote Estoque do ensaio. As evidências estão em `artifacts/uefi-qualification/integrated-stock/raw-proof/sectors.json`. A candidata `0.1.17-b4709d0900a4-estoque-e85a3f410c1a` inclui oito instaladores e teve os 1.005 componentes conferidos por tamanho e SHA-256, incluindo os hashes dos instaladores comparados com o catálogo dentro do ZIP.

A triagem confirmou as assinaturas do WinRAR 7.30 x64 PT-BR e do cliente público AnyDesk. Esses binários ficaram fora da candidata enquanto se confirma a autorização de uso comercial. O MSI corporativo do TeamViewer continua dependendo do catálogo autorizado pela TI. [WinRAR](https://www.rarlab.com/download.htm) · [AnyDesk](https://support.anydesk.com/docs/install-anydesk) · [TeamViewer](https://www.teamviewer.com/en/global/support/knowledge-base/teamviewer-remote/deployment/mass-deployment-user-guide/download-the-msi-installer-7-10/)

### Consolidação de 18/12/2026

O Windows Estoque iniciou sem ISO, concluiu o OOBE e atingiu a área de trabalho. O primeiro logon disparou a instalação do Chrome sem execução manual, registrado em `integrated-stock/boot-stock-whpx-resume-20261217-142850/screen-143832.png` dentro de `artifacts/uefi-qualification`. Uma segunda solicitação UAC, causada pelo início simultâneo da entrada Run, foi identificada no laboratório e corrigida no commit `04d5f87` com teste direcionado do mutex.

A VM existente foi reaberta com seu mesmo QCOW2 e firmware. O diário preservado confirmou sete instalações com código 0, concluiu o provisionamento após as senhas individuais e registrou Admin no grupo de administradores e Master no grupo de usuários. O mapeamento Nexcore é único, há sete favoritos gerenciados e as duas abas previstas. O registro compacto foi extraído por porta serial em `artifacts/uefi-qualification/integrated-stock/resume-check-20261218-092502/validated-machine.json`.

A candidata `0.1.17-04d5f8782f0b-estoque-e85a3f410c1a` contém a correção da solicitação duplicada. Os 1.005 componentes e os oito instaladores foram novamente verificados. A regressão de consolidação passou com 161 testes em `artifacts/test-results/masterdeploy-017-stock-consolidation.trx`. O roteiro físico aceita o catálogo parcial sem Office, WinRAR, AnyDesk e TeamViewer.

O primeiro login de Master instalou automaticamente o MicroSIP 3.23.11, registrou `MicroSipReady=1` no HKCU e manteve a conta sem privilégios administrativos. A associação efetiva HTTP/HTTPS retornou `ChromeHTML`. A leitura também confirmou os sete URLs em ordem, a barra de favoritos, as duas abas, a entrada única no hosts e a política `NoChangingWallPaper=1` com o fundo verde naval. O registro estruturado está em `artifacts/uefi-qualification/integrated-stock/resume-check-20261218-092502/validated-master.json`. Os sete instaladores da máquina somaram 680 s pelos registros individuais. O intervalo total do ensaio virtual inclui interrupções e retomadas e não constitui medição de desempenho físico.

## Aceite físico e correções 0.1.19

Em 21/12/2026, o operador confirmou o boot UEFI/GPT do KingFast de 120 GB em outro computador, reconhecimento de hardware, instalação automática dos aplicativos previstos salvo Office, contas Admin e Master, fundo verde naval e entrada CloudNexcore. O relato não individualiza os instaladores comerciais anteriormente pendentes. A indisponibilidade externa do Nexcore também afetava outras estações e o hosts estava correto. O reparo 0.1.19 conserva esse arquivo.

A evidência virtual do Chrome verificou valores persistidos no Registro. Faltava confirmar o resultado no navegador em hardware real. A correção grava as políticas da máquina e do SID de Master, incluindo perfil carregado, nomeia a pasta gerenciada Master Health e mantém as sete entradas e duas abas em ordem. O Chrome recebe também `initial_preferences` e um arquivo HTML de favoritos para novos perfis, inclusive em estações sem domínio. O navegador pode limitar políticas de inicialização sensíveis em ambientes sem gerenciamento e as preferências iniciais só alcançam novos perfis. O aceite deve conferir `chrome://policy` e a interface da conta Master. [Favoritos gerenciados](https://chromeenterprise.google/policies/managed-bookmarks/) · [Configuração pelo Registro](https://support.google.com/chrome/a/answer/9131254) · [Preferências iniciais](https://support.google.com/chrome/a/answer/187948) · [Importação de favoritos em primeiro uso](https://chromium.googlesource.com/playground/chromium-org-site/+/master/administrators/configuring-other-preferences.md)

Quando a TI confirmar as extensões, forneça `chrome-extensions.json` com uma lista de objetos `{ "id": "ID OFICIAL DE 32 LETRAS" }` (substitua o exemplo pelo identificador real da Chrome Web Store). A lista é validada e acrescentada à política existente com a URL de atualização da loja. Não são incluídos IDs presumidos. O pacote da logo aceita `logo.png` oficial com transparência e compõe um BMP 3840×2160, mantendo RGB 12,55,59 e a marca centralizada proporcionalmente. A política de ajuste preserva a proporção e a restrição continua no SID Master. Use `-StockLogo` e `-StockExtensions` na publicação quando os arquivos aprovados estiverem disponíveis. [Política de extensões](https://chromeenterprise.google/policies/extension-install-forcelist/) · [Política de papel de parede](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-admx-desktop#wallpaper)

### Corrigir um computador já implantado

1. Encerre o Chrome e a sessão Master, entre em Admin e transfira o pacote de reparo 0.1.19 para uma pasta local do computador de destino. Se fornecidos, coloque `logo.png` e `chrome-extensions.json` ao lado do script.
2. Abra o Windows PowerShell x64 como administrador na pasta extraída e execute:

```powershell
.\Invoke-MasterHealthStock.ps1 -RepairConfiguration -TargetComputer $env:COMPUTERNAME -Apply -Confirm
```

3. Entre novamente em Master. Em `chrome://policy`, recarregue as políticas e confira `ManagedBookmarks`, `BookmarkBarEnabled`, `RestoreOnStartup`, `RestoreOnStartupURLs` e `ExtensionInstallForcelist` quando configurada. Abra uma nova sessão do Chrome e valide a pasta Master Health e as duas abas. Se o navegador rejeitar políticas de inicialização por gerenciamento, configure as duas URLs em `chrome://settings/onStartup`. Se o usuário já tinha perfil e precisar importar os links individuais, use o HTML `MasterHealth-Favoritos.html` em Program Files\Master Health Estoque no gerenciador de favoritos, somente quando os links ainda estiverem ausentes. Confirme em `chrome://extensions` as extensões oficiais e o fundo da área de trabalho. Em caso de divergência, exporte as políticas efetivas pela página `chrome://policy`.

O modo de reparo aplica configurações idempotentes, preserva os aplicativos e contas existentes, não reaplica o provisionamento inicial, não chama DISM e não toca no hosts. Ele mantém os favoritos pessoais usando políticas e importação oficial quando necessária. O pacote de reparo não inclui Office ou extensões sem aprovação.

Validação de desenvolvimento da 0.1.19: fixtures PowerShell 5.1 passaram com favoritos ordenados, barra, URLs de inicialização, mesclagem de extensões sem duplicação, rejeição de ID inválido, preferências iniciais preservando valores alheios, composição proporcional de imagem sintética e reparo sem catálogo de instaladores. O StorageLab compilou sem avisos e três testes direcionados do cache e selo Estoque passaram. Nenhum SSD foi regravado. A confirmação efetiva do Chrome na conta Master do computador físico é o próximo aceite.

Identidade visual aprovada pelo operador: `assets/stock/wallpaper.png` contém a marca branca, degradê verde e a legenda dourada “Nascidos para brilhar” próxima à base. A publicação Estoque inclui essa imagem por padrão, com ajuste proporcional e bloqueio somente para Master. Os arquivos quadrados `account-master.png` (verde) e `account-admin.png` (preto) são convertidos para os tamanhos de foto de conta Windows e registrados por SID local, tanto na preparação inicial quanto no reparo. As fixtures confirmaram as duas imagens distintas e a reaplicação. A exibição efetiva na tela de entrada física deve ser conferida após sair e entrar nas contas.

### Office

O pipeline existente aceita o `setup.exe` oficial do Office Deployment Tool, XML corporativo e SHA-256 de ambos. A 0.1.19 reforça a assinatura Microsoft antes da execução e na publicação. Para concluir, a TI deve informar edição/ano ou plano Microsoft 365, produto/canal, arquitetura (compatível com os componentes Office existentes), idioma, método de ativação licenciado e disponibilizar o ODT e XML aprovados. Licenças e chaves permanecem fora do repositório e da imagem. Microsoft 365 Apps no Windows 10 recebe atualizações de segurança até outubro de 2028, com limitações de suporte. Office LTSC 2024 tem suporte oficial no Windows 10 LTSC 2019/2021, e a compatibilidade de Windows 10 Pro precisa ser determinada para a edição licenciada. [Office Deployment Tool](https://learn.microsoft.com/en-us/deployoffice/overview-office-deployment-tool) · [Microsoft 365 no Windows 10](https://learn.microsoft.com/en-us/microsoft-365-apps/end-of-support/windows-10-support) · [Office LTSC 2024](https://learn.microsoft.com/en-us/office/ltsc/2024/overview)

O fluxo automático completo foi observado na imagem de laboratório já preparada. A correção posterior da elevação duplicada foi validada por fixture direcionada e conferência do pacote final. A próxima rodada consiste na homologação física da candidata autorizada, preservando a operação 0.1.16.
