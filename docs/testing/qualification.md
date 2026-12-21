# Estratégia de testes e homologação

`dotnet test MasterDeploy.sln -c Release` executa testes de política, planejamento, motor, SQLite, hash, diagnóstico e carregamento da janela WPF em STA. Os testes criam arquivos temporários e observações sintéticas. O processo do Windows que coleta armazenamento fica fora desse caminho.

## Ensaio virtual de Windows 10 Pro x64

Nos ensaios iniciais em QEMU, o índice 4 da ISO foi aplicado ao QCOW2 em modo BIOS/MBR. DISM, BCDBoot, Bootsect e BCDEdit retornaram código zero. Os discos virtuais protegido e substituto conservaram o SHA-256. O boot do clone de 48 GiB com WHPX e um processador virtual chegou à seleção de região sem ISO. O ensaio e os resultados da troca de destino estão em [Avaliação da implantação Legacy/MBR](intermediate-image.md).

## Ensaio integrado de 11 de dezembro de 2026

O ensaio começou em **Preparar imagem** na interface candidata e usou a capacidade e os setores 512/512 observados em leitura no SSD externo. O convidado isolado aplicou Windows 10 Pro x64, índice 4 do ESD, em um QCOW2 de 480.103.981.056 bytes lógicos. O MBR validado contém sistema NTFS ativo de 500 MiB, Windows NTFS e recuperação de 2 GiB. DISM, BCDBoot e Bootsect retornaram código zero. O registro offline do WinRE e o ajuste do tipo da partição também retornaram código zero. A inicialização do ambiente de recuperação permanece pendente.

A preparação levou 45 min 32 s. A cópia gravou 10.434.445.312 bytes em 23 min 27 s, cerca de 7,07 MiB/s. A fase de cópia inteira, incluindo inicialização do ambiente e verificações, levou 33 min 55 s. A comparação integral aprovou os setores lógicos do clone. A origem e os dispositivos virtuais protegido e substituto conservaram seus hashes. A VM iniciou em BIOS apenas com o clone por IDE e chegou à tela de região em cerca de oito minutos. A captura mostra Brasil selecionado. A imagem-base do clone conservou seu SHA-256 após o encerramento da VM. O diretório do ensaio atingiu 19,87 GiB de arquivos no pico amostrado.

O ensaio principal usou uma compilação candidata feita durante a integração. O pacote protegido de entrega é o 0.1.12, commit `1c83239`, com 1.004 componentes verificados e 103 testes aprovados. Ele corrige a falha de escrita observada na exportação RAW anterior. A nova modalidade cria o arquivo esparso no NTFS antes da conversão. A conversão de tamanho real ocupou 9,66 GiB. A regressão de 35 GiB confirmou a comparação integral, a cauda zerada e a geração do selo. Os ensaios de aceite e recusa do UAC foram feitos na versão protegida 0.1.11. O código de elevação e o protocolo de leitura foram preservados no 0.1.12.

Os relatórios, o manifesto, a captura do Windows e as medições são artefatos locais de homologação. O procedimento de escrita abaixo requer uma nova sessão expressamente autorizada.

## Matriz manual para hardware descartável autorizado

Registre versão do aplicativo, edição/build da estação, firmware, adaptador, identificadores de laboratório mascarados, pré-condições, evidência, resultado e responsável. Comece cada linha inventariando os discos protegidos e compare sua identidade e estado após a sessão.

| Cenário | Evidência de aceitação | Estado |
| --- | --- | --- |
| USB BOT, UAS, SATA e gabinetes de marcas/capacidades distintas | Comparação com inventário do Windows, partições e topologia | Pendente |
| Adaptador sozinho, SSD sem alimentação, driver indisponível e SMART ausente | Relatório distingue evidência, hipótese e informação indisponível | Pendente |
| USB com série ausente/duplicada, identificação contraditória e múltiplos dispositivos novos | A sessão recusa autorização | Pendente |
| Boot, sistema, paginação, WinRE, app, ISO ou área de trabalho no alvo | A execução termina antes da primeira escrita | Pendente |
| Desconectar, reconectar, renumerar e trocar letra ou caminho entre fases | Evidência demonstra proteção dos discos e volumes antes, durante e depois | Pendente |
| Windows 10 x64 Legacy/MBR e Windows 10/11 x64 UEFI/GPT em disco descartável | Verificações de partições e boot no computador de destino, com WinRE conforme suporte | Pendente |
| Mídia UEFI, Legacy, firmware compatível e WIM acima de 4 GiB | Verificar cópias e partes WIM e iniciar instalador em VM e hardware aprovado | Pendente |
| Encerramento forçado, indisponibilidade de auditoria e erro por ferramenta | Estado físico inspecionado e retomada somente com planejamento e autorização novos | Pendente |
| Distribuição e acessibilidade | Instalação em estações alvo, navegação por teclado, leitor de tela e escala | Pendente |

Ensaios com escrita física exigem autorização específica, laboratório isolado e discos descartáveis. A versão 0.1.11 oferece leitura, simulação, preparação da imagem e validação de cópia e boot em máquinas virtuais. O acionamento da gravação física permanece bloqueado.

## Regressão da pré-verificação física

A suíte usa pequenos metadados WIM sintéticos para cobrir índices variáveis, versões e edições incompatíveis, ambiguidade e limites do XML. Também cobre prazo e consumo único por sessão, o layout de prévia MBR e a troca de SSD com o mesmo modelo, capacidade e número. O teste de canal usa um pipe local e verifica os PIDs e a serialização sem solicitar UAC. A versão 0.1.11 foi instalada em Arquivos de Programas e verificada contra o manifesto de 1.004 componentes. Em duas aceitações do UAC, o auxiliar retornou a pré-verificação de leitura com a gravação bloqueada. Duas recusas retornaram `UacRecusado` sem iniciar a consulta elevada. A escrita e o boot em hardware permanecem pendentes.

## Reutilização do mestre

Uma nova execução do fluxo de preparação aprovou o mesmo arquivo QCOW2 usado no ensaio integrado, usando a geometria registrada do Kingston externo. A prova iniciou com um processo que recusava toda chamada ao motor virtual e terminou registrando a reutilização e o SHA-256 original. O comparador do QEMU aprovou a equivalência integral entre o mestre e o RAW esparso de diagnóstico. O SHA-256 do mestre QCOW2 após o boot anterior é `015596ABDDF66F942DA215C874641ED65A4E1091BDE0F2B782964F31B3A82327`.

## Uma imagem mestre para várias capacidades

A matriz de bancada usou o mestre QCOW2 do Windows 10 Pro x64 produzido no ensaio da 0.1.12. Foram aprovadas cinco derivações para capacidades lógicas de 120.034.123.776 bytes, 240 GB, 480 GB, 500 GB e 1 TB. Cada convidado WinPE ajustou somente o overlay, reconfigurou boot BIOS e recuperação e entregou uma imagem QCOW2 autônoma. A comparação integral com o overlay foi aprovada e os hashes do mestre e dos dispositivos virtuais protegidos foram preservados. Nenhuma dessas cinco execuções repetiu a aplicação do Windows pelo DISM.

A imagem de 120.034.123.776 bytes, que corresponde à capacidade do KingFast observado em leitura, iniciou sem ISO em BIOS e chegou à seleção de região do Windows. O hash do QCOW2 permaneceu igual após o boot em snapshot. Os outros quatro casos verificaram layout, configuração de boot, recuperação e equivalência de setores. O relatório local registra as partições de cada capacidade e o total de 115 testes automatizados aprovados.

O Windows preparado usava 9.925.279.744 bytes no NTFS no ensaio de adaptação. Esse valor é diferente da capacidade lógica do mestre e da ocupação do RAW esparso. O plano Legacy exige pelo menos 37.033.607.168 bytes para o layout base. O limite real de redução do NTFS pode exigir uma unidade maior. O caminho de compatibilidade usa SHA-256 da ISO, edição, índice, capacidade em bytes, setores e alinhamento, independentemente de fabricante, modelo e número do SSD.

O script `lab/Test-LegacyCapacities.ps1` reproduz a matriz com um mestre aprovado, uma ISO e o motor local. Os resultados autorizam reutilização virtual e geram insumos para a homologação. A versão instalada continua com a trava de gravação física.

## Procedimento para a primeira homologação física

Use uma estação de bancada separada da estação em uso. Inicialize a bancada pelo próprio disco de trabalho e desconecte os demais discos de dados que puderem ser removidos, mantendo um inventário dos discos necessariamente conectados. Use um SSD descartável e explicitamente autorizado, conectado pelo adaptador USB/SATA que será avaliado. A autorização deve identificar a estação, o SSD e o ensaio. Registre capacidade, barramento, identidade, geometria, estado das partições e hashes da imagem preparada. Verifique se a unidade de boot, o Windows ativo, paginação, WinRE, arquivos temporários, ISO e dados do aplicativo estão em outros discos. Registre o inventário dos discos protegidos antes e depois.

1. Identifique o disco de boot e de sistema da bancada e o SSD externo por interface, série observada, barramento, topologia e capacidade. Use o número do disco somente como dado auxiliar. Confirme a capacidade exata do plano e setores lógicos e físicos de 512 bytes, com alinhamento zero. Faça a pré-verificação em leitura pelo auxiliar protegido. Recuse identidade ambígua, disco com volume crítico ou qualquer divergência.
2. Revalide o SHA-256, a ISO e o relatório do QCOW2 aprovado para a capacidade do SSD. Use o RAW existente se o selo e todos os parâmetros corresponderem ao plano. Para outra capacidade, use a imagem derivada e o comando `materialize-raw` do motor para gerar `sectors.raw` e `sectors.json` em armazenamento local da bancada. O motor compara os setores, calcula o SHA-256 e vincula o RAW ao SHA-256 do QCOW2 autorizado, à ISO, ao índice e à capacidade. Com outra capacidade, o QCOW2 autorizado é a imagem derivada. Faça a transferência apenas com um selo conferido e associado ao plano autorizado. O RAW já comparado e selado do ensaio de 480.103.981.056 bytes conserva essa capacidade lógica.
3. Após autorização e com um build que exponha o executor físico para a homologação, fixe o destino no handle de gravação. Valide as extensões de cada volume por GUID e offset, bloqueie e desmonte apenas os volumes do SSD autorizado e mantenha seus handles. Confira novamente identidade e geometria e registre a intenção de forma durável antes do primeiro bloco. Encerre antes de escrever se algum controle falhar.
4. Grave todos os setores, inclusive zeros, pelo mesmo handle. Revalide antes de cada bloco, interrompa diante de perda de identidade ou erro de E/S e impeça reabertura automática. Sincronize os dados, releia e compare toda a capacidade pelo mesmo handle e só então libere os volumes. Se houver escrita parcial, registre o estado e reserve o SSD para inspeção.

5. Arquive a intenção, a sincronização, a comparação dos dados relidos e o inventário final. Com a operação encerrada, retire o SSD com segurança. Instale-o no computador de destino em SATA e selecione Legacy BIOS e o SSD preparado como unidade de boot. Retire ISO, pendrive e outras mídias de inicialização. Confirme a tela de região e, em seguida, verifique WinRE. Em uma rodada separada e autorizada, simule a perda do SSD em bancada e confirme a interrupção, a ausência de reabertura automática e a necessidade de nova autorização. Arquive as evidências separadamente.

## Revisão de prontidão física da 0.1.13

O pacote 0.1.13 consolida a Golden Image adaptável e mantém o comando **Criar SSD** desativado. O auxiliar elevado oferece a pré-verificação em leitura. A entrada de gravação também bloqueia a chamada antes de abrir um handle gravável ou bloquear volumes.

| Controle | Estado e limite |
| --- | --- |
| Identidade e proteção | A pré-verificação cruza inventário, interface, partições, volumes e caminhos críticos. O adaptador físico usa caminho de interface, série comunicada pelo storage, número auxiliar, capacidade e alinhamento pelo handle. A bancada deve provar que a ponte expõe uma identidade do SSD que muda com a mídia. Série da ponte, modelo e número do Windows isolados são insuficientes. |
| Autorização | A sessão tipada e de uso único atualmente protege a consulta em leitura. A futura rota de gravação precisa vincular autorização, identidade, geometria e selo da imagem derivada à sessão privilegiada. O gate atual permanece obrigatório. |
| Exclusividade | O código do adaptador confere GUID e extensão, bloqueia cada volume antes de desmontar e mantém os handles. Falhas fecham os handles. A bancada deve exercitar volume ocupado e verificar o vínculo após cada mudança de topologia. |
| Transferência e interrupção | O núcleo verifica o SHA-256 da origem e usa um único handle com revalidação por bloco. Escreve a capacidade lógica inteira, inclusive zeros do RAW esparso. A primeira perda de identidade ou falha de E/S encerra a sessão. Qualquer escrita parcial exige inspeção e uma nova autorização. |
| Persistência e verificação | O código prevê write-through, flush e comparação de todos os bytes relidos pelo mesmo handle. Uma leitura independente após remoção segura, reconexão e nova identificação deve verificar o SHA-256 do destino completo. Essa segunda etapa ainda depende da homologação. |
| Diário | Há intenção durável antes do primeiro bloco e registro do sucesso ou da falha no trecho de transferência. A rota futura precisa cobrir também falhas de abertura e de lock, última etapa, faixa confirmada ou incerta na interrupção e os hashes da verificação independente. |

### Ensaio do adaptador USB/SATA

1. Use bancada isolada, com o Windows de trabalho em disco protegido, o adaptador identificado e dois SSDs descartáveis fisicamente etiquetados. Registre a topologia USB, identificadores comunicados, capacidade, geometria, extents e hashes de controle do substituto. Faça a rodada inicial só em leitura, incluindo reconexão e troca no mesmo adaptador, quando suportada. Uma identidade que persiste após trocar a mídia reprova o adaptador para gravação.
2. Após autorização específica e disponibilização da rota de escrita, execute primeiro o caso de volume ocupado. O lock deve falhar antes do primeiro setor gravado. Para o caso de sucesso, use alvo previamente preenchido, inclusive nas regiões zeradas do RAW. Confira os zeros por releitura, faça flush e verifique os setores pelo handle original. Em nova sessão só em leitura, após remoção segura e reconexão, confirme identidade e compare o SHA-256 de toda a capacidade com o selo.
3. Em rodadas descartáveis separadas, desconecte durante a escrita e durante a verificação. Depois, substitua pela segunda unidade, incluindo cenário em que o Windows reaproveite o número ou que a ponte apresente a mesma identidade. O esperado é falha, encerramento do handle, registro da faixa incerta, ausência de reabertura automática e preservação do substituto e dos discos protegidos. Compare os hashes de controle. Tente a troca atrás da mesma ponte apenas se a bancada e o adaptador suportarem esse procedimento.
4. Somente após passar nos controles, teste o boot do SSD gravado em SATA no equipamento de destino, em Legacy BIOS, sem mídia de instalação. Registre a tela inicial do Windows e o estado do WinRE.

### Tempos

A adaptação histórica do QCOW2 de 120.034.123.776 bytes levou 19 min 59 s no ensaio virtual. Esse resultado foi reaproveitado na 0.1.13. O teste de configuração inicial em VM levou cerca de 10 minutos. A transferência e a verificação físicas seguem sem medição nesta estação. A uma taxa sustentada hipotética de 80 a 160 MB/s, cada passagem completa do dispositivo de 120,03 GB leva cerca de 12,5 a 25 minutos. Uma escrita e uma releitura levam 25 a 50 minutos nessa hipótese, além de validação da origem, flush e eventual releitura independente após reconexão.

## Comparação física da candidata 0.1.17

A referência existente da 0.1.16 é o KingFast ATA final `0012` com 120.034.123.776 bytes e setores 512/512. O ensaio Legacy mediu 14 min 26 s de preparação, 9 min 57 s de gravação com flush, 9 min 18 s de verificação pelo handle original e 33 min 41 s do clique à liberação. A releitura avançada após reconexão durou 31 min 41 s na interface e retornou SHA-256 divergente. As diferenças amostradas na MFT e a auditoria funcional foram registradas no [histórico da 0.1.16](sparse-clone-0.1.16.md).

1. Agendar uma única passagem da candidata em SSD descartável autorizado. Para comparar com a referência, usar a mesma estação, ponte, porta, geometria, ISO, capacidade, RAW e mapa. Registrar o estado inicial do SSD e do cache. Comparar a duração total com a referência somente se as condições forem comparáveis. Se a distribuição de resíduos ou o firmware diferir, publicar os tempos por fase e as condições de cada rodada.
2. Registrar horário do clique, intenção de gravação, final do flush e final da verificação no mesmo handle. Registrar bytes aceitos na escrita, bytes relidos após flush e bytes confirmados zerados antes do flush. A cobertura esperada é a capacidade do alvo. A releitura pós-flush deve cobrir os blocos gravados e as janelas limpas. Uma ausência de evidência, perda de identidade ou erro de I/O encerra a sessão.
3. Em UEFI/GPT, usar o RAW e o mapa do perfil GPT para a capacidade escolhida. Confirmar o layout EFI, MSR, Windows e Recovery e iniciar no equipamento de destino em UEFI sem mídia de instalação. O aceite funcional exige concluir o OOBE e chegar à área de trabalho. Manter os resultados Legacy e UEFI separados.
4. Avaliar a releitura integral após reconexão apenas quando a garantia bit a bit for requerida. Usar Opções avançadas e medir essa operação separadamente. Registrar se o Windows montou os volumes antes da releitura, pois diferenças após montagem precisam ser investigadas antes de atribuir a causa ao gravador.

### Ensaio consolidado · UEFI e Master Health Estoque

Em 18/12/2026, a pré-homologação da candidata 0.1.17 identificou por ATA IDENTIFY via SAT12 e SAT16 o Kingston SA400S37480G USB, firmware 020KST17, série final FBBB, 480.103.981.056 bytes e setores 512/512. O SSD interno de mesmo modelo e capacidade tem série final FA2F e continua protegido. A versão 0.1.16 permanece instalada. A preparação física depende de autorização explícita vinculada ao destino e à imagem.

A base UEFI de 48 GiB foi ampliada em um overlay QCOW2 descartável, sem nova aplicação do Windows. O laboratório exige expansão GPT, remonta as partições EFI/Windows/Recovery, preserva o WinRE, reposiciona a recuperação, estende o NTFS, recompõe BCDBoot e BCD e verifica o layout da cópia consolidada. O `adapt-uefi-whpx` foi aprovado na capacidade exata do Kingston: 477.664.116.736 bytes planejados para Windows, SHA-256 da base original `8BA59C154E7467FC9385AF790F2A61CBC6D7886008FF0EBEED82417117183FF2` e da cópia adaptada `6F9981C26A7C9D9B8463999B55AEF28186779B4BCF0761707D25E7271F03A38C`. O relatório confirma os discos virtuais protegidos preservados e todos os comandos de boot e recuperação concluídos. Evidência local: `artifacts/qualification-017-uefi-480/run-20261218-145015-cd81cfff58ae4fd0bcb47c9d57687d7a/relatorio.json`. Tempo de execução do laboratório: 22 min 21 s, excluídas as verificações iniciais da origem e as tentativas anteriores do ajuste GPT. A nova operação é isolada no laboratório e não altera o executável instalado.

O executor virtual original da instalação 0.1.17 aplicou o pacote Estoque `2C298B4277EE5EF17B69360BD1711B8E92190E3D1EBFFCE8DF5C44995200BE1C` à base expandida. O relatório registrou `DEPLOY:stock-staged`, layout validado, discos protegidos preservados e QCOW2 autônomo de SHA-256 `FEFD890CCAFBC0DC22B4AD57E7BF5F9C54D81725AA73216F53A87EE0EDA7F500`, em 21 min 44 s de execução do laboratório. A imagem está registrada no cache local `ImageRuns/730c14dcd9d448f28620075a99d8f85f/run-20261218-151630-41291dfde76c41f3bdb07894afdf11c1`. O aceite do boot físico e do provisionamento pós-OOBE permanece pendente.

A primeira exportação passou na comparação QEMU e falhou com erro de espaço do Windows durante a leitura sequencial para SHA-256; o tratamento de falha removeu o RAW incompleto. A causa exata da queda de espaço do volume não foi demonstrada (a consulta administrativa de armazenamento de sombra foi cancelada). Uma segunda exportação do mesmo QCOW2, com comparação QEMU, validação GPT e hash lógico por extensões NTFS, concluiu em 52 min 8 s. O RAW tem 480.103.981.056 bytes lógicos e 11.742.281.728 bytes efetivamente alocados, segundo GetCompressedFileSizeW; o mapa contém 2.856 blocos que cobrem 11.742.240.768 bytes, inclui as extremidades do disco e sela 468.361.740.288 bytes de zeros lógicos. SHA-256 RAW `389C1920BFC7DBE0804B15080BBCD1D35351A004987D84BC968D90C7D6ECC6A9`; mapa `A8B8A3EB16CBF35E1DC52A9FE407153CC73B22B036F114616935F352B985DE30`. Os dois permanecem no cache da imagem Estoque acima.

A correção integra `materialize-sparse` ao fluxo Criar SSD. O auxiliar valida os hashes dos blocos e o hash lógico integral, utilizando a consulta de alocação do mesmo handle NTFS para as lacunas comprovadamente não alocadas. Lacunas sem essa prova continuam sendo lidas. A estratégia mantém a limpeza e verificação físicas, inclusive em SSD reutilizado. A adaptação UEFI passou ao fluxo normal com prioridade para cache exato, expansão a partir de uma base compatível e preparação compacta de 48 GiB quando não existe mestre. As duas bases básicas aprovadas de 48 GiB e 480 GB foram cadastradas no cache local por links físicos NTFS para os mesmos arquivos, marcados somente leitura, sem duplicar a ocupação ou alterar os bytes. A instalação protegida 0.1.17 permanece imutável; a candidata com a correção utiliza 0.1.18. A versão operacional 0.1.16 permanece disponível.

Os testes direcionados verificaram expansão e reutilização Legacy/UEFI, expansão Estoque, preparação compacta inicial e prova de alocação em arquivo NTFS real, com rejeição de manifesto que omite dados. A regressão final de 167 testes passou, e o StorageLab compilou sem erros ou avisos. O inventário mais recente detectou um KingFast USB de 120 GB no lugar do Kingston de 480 GB. Nenhum dos dois recebeu escrita física nesta etapa. O destino previsto exige reconexão, confirmação ATA e autorização explícita para a imagem selada acima.

### Preparação operacional 0.1.18 · KingFast 120 GB

Em 18/12/2026, o operador mudou o destino para o KingFast de laboratório. A candidata 0.1.18, commit `654431f`, foi instalada em paralelo e conferiu 1.005 componentes; a 0.1.16 operacional permaneceu instalada. A identificação somente leitura por SAT12/SAT16 apresentou série ATA final 0012, SHA-256 da série `5729E1D8D33A0831078775A6CD5D48D3B325F26C947B065C2395D69DC5459862`, firmware T0219B0, 120.034.123.776 bytes e setores 512/512. O Kingston interno permaneceu marcado como boot e sistema. Evidência: `artifacts/qualification-018-kingfast-ata-3ffb7be02df54ca4b5535eb074056333.json`.

O botão Criar SSD foi acionado às 16:22:57, com Windows 10 Pro x64 índice 4, UEFI e Estoque. O cache reaproveitou a base UEFI compacta de 48 GiB, preservou a origem e aprovou a expansão GPT (18 min 6 s de laboratório). O pacote Estoque foi aplicado sobre a cópia de 120 GB sem DISM (18 min 9 s de laboratório). QCOW2 final `9249FA9AF3296D1F0C0EA3D26927E336949A73C5FC1879C9EB919DC40C171BA8`. A exportação esparsa, comparação e selamento terminaram às 17:32:53, 1 h 9 min 55 s após o clique. O mapa tem 2.856 blocos, 11.740.798.976 bytes de dados alocados e cobertura das extremidades. SHA-256 RAW `B87352DC4D9DD7B8F434AD6E2C3CFF3EEFBBC3F431A6E176D7E7C4B18F4A04EB`; mapa `8C14498AEF45AB8F41E538998650E709F42851783FE089D7C7099F591219CA99`. Cache: `ImageRuns/de9a9c63568b4bafbc3a1b4ae225afbb`. Relatórios de preparação: `ImageRuns/22ed6bfdbc9b4cf190daa1cc9c8bce28`. Marcos: `artifacts/qualification-018-kingfast-ui.ndjson`.

A falta de espaço foi tratada com autorização do operador para remover apenas discos virtuais descartáveis de ensaios anteriores. Os relatórios, mestres atuais, RAWs selados e versões instaladas foram preservados. Foram removidos quatro clones da matriz de capacidades, três QCOW2 de laboratório antigos e dois discos de VMs de ensaio Estoque (`stock-lab/stock-trial.qcow2` e `integrated-stock/boot-stock-whpx-resume-20261217-142850/trial.qcow2`), mantendo evidências e logs. A alteração de espaço observada durante o selamento permanece sem causa confirmada. O auxiliar solicitou UAC após o preparo, mas o Windows registrou recusa às 17:34:54. Nenhuma gravação física foi iniciada. A próxima execução deve reutilizar diretamente o RAW e o mapa, confirmar novamente a identidade ATA e obter autorização da gravação exclusivamente no KingFast.

### Gravação física 0.1.18 · KingFast UEFI Estoque

Ainda em 18/12/2026, o operador autorizou explicitamente a gravação exclusiva do KingFast ATA final 0012, firmware T0219B0, capacidade 120.034.123.776 bytes. A 0.1.18 instalada, commit `654431f`, executou Criar SSD às 18:01:15 e reutilizou o RAW e mapa selados acima. O auxiliar confirmou ATA IDENTIFY, chave nativa `12093E7E0EB18A6413F6FC72DD69980CFCEAB1119350088B3EA3ECC698D8C599`, geometria 512/512, alinhamento 0, hashes autorizados e proteção do disco interno. O diário persistente da operação `fa6ff819-6d0f-4c61-adb0-2e3ac8715a36` encontra-se em `C:/Program Files/Master Deploy/PhysicalTransfers/fa6ff8196d0f4c61adb02e3ac8715a36.jsonl`.

| Etapa | Medição |
| --- | --- |
| Clique até validação privilegiada, incluindo UAC e confirmação | 1 min 43 s |
| Validação do RAW e mapa antes do lock | 12 min 55 s |
| Gravação inteligente, inspeção das lacunas, limpeza necessária e flush | 11 min 33 s |
| Releitura dos bytes gravados após flush | 1 min 48 s |
| Clique até conclusão | 27 min 59 s |
| Bytes escritos e relidos após flush | 11.888.320.512 |
| Dados do mapa | 11.740.798.976 |
| Limpeza de resíduos | 147.521.536 bytes |
| Lacunas verificadas como zero antes do flush e preservadas | 108.145.803.264 bytes |
| Taxa efetiva média da fase de gravação/inspeção/flush | 17,15 MB/s |
| Taxa média dos dados até a primeira limpeza (inclui procura da primeira faixa residual) | 47,56 MB/s |

O diário registra flush concluído às 18:27:27 e releitura concluída às 18:29:15, sem falha. O auxiliar encerrou, e a interface informou que o SSD pode ser ejetado. O Kingston interno continuou marcado como boot e sistema. A releitura integral independente não foi repetida. Em relação ao ensaio 0.1.16 Legacy básico, o tempo do clique até liberação caiu de 33 min 41 s para 27 min 59 s e a verificação após flush de 9 min 18 s para 1 min 48 s. Os perfis e o conteúdo anterior no destino diferem. A aprovação da inicialização física UEFI, do OOBE e do provisionamento automático Estoque permanece condicionada ao resultado no computador de destino.

### Independência de hardware · 0.1.20

Auditoria: Get-Disk já enumerava todos os barramentos e a geometria reportada; o seletor ocultava os discos não USB. O auxiliar já usava SAT16/SAT12, propriedades ATA/NVMe, handle persistente e autorização por identidade nativa. A matriz virtual de capacidades Legacy e expansão UEFI de base compacta foi preservada. Ausência de série/UniqueId da ponte anteriormente impedia avançar à pré-verificação mesmo quando existia uma interface inequívoca.

| Transporte ou geometria | Implementação e evidência |
| --- | --- |
| SATA/NVMe diretos, RAID | Detecção e diagnóstico, proteção física mantida. Nesta estação, Kingston interno RAID com boot, sistema e paginação confirmados em leitura. |
| USB/SATA UASP | SAT e fluxo já homologados em KingFast de 120 GB, Legacy e UEFI Estoque. A consulta 0.1.20 confirmou UASP por ancestralidade do KingFast conectado, setores 512/512, sem escrita. Outras provas de identidade de KingFast, Kingston e WALRAM estão em [0.1.15](physical-0.1.15.md). |
| USB/SATA BOT | Detecção pelo serviço USBSTOR; os mesmos comandos ATA/SAT são tentados se suportados. Cobertura sintética da política e apresentação, homologação física BOT pendente. |
| ATA direto via pass-through | Nova consulta `IDENTIFY DEVICE` somente data-in, parser e descritores inválidos testados. Compatibilidade do adaptador real ainda precisa ser observada. |
| USB/NVMe | Inventário USB genérico e consulta de controlador NVMe quando exposta pelo driver; controlador com mais de um namespace ou identidade insuficiente é recusado. Parser sintético, sem homologação física USB/NVMe. |
| 512e e 4Kn | Identificação explícita pela geometria; gravação bloqueada. O motor segue qualificado para 512/512 e alinhamento zero. |
| Ponte com série/UniqueId ausentes ou zerados | Pré-verificação de interface única e comparação de evidências; autorização só após identidade nativa, proteção dos caminhos e demais controles existentes. Colisões válidas simultâneas continuam bloqueadas. Validação sintética; escrita física nesta nova condição pendente. |

Nenhum SSD físico foi gravado na 0.1.20. O próximo ensaio de bancada poderá testar BOT e USB/NVMe apenas em leitura, com troca de mídias de mesma capacidade, comparação de identidade nativa, geometria e resultado de recusa. A aceitação de novos adaptadores exige evidência da mídia e autorização própria; não depende de cadastro de VID/PID ou de fabricante.

Validação da candidata: 74 testes direcionados iniciais de identidade, proteção, executor e interface aprovados; regressão de 177 testes aprovada após a integração; dois testes adicionais de capacidades fora dos limites aprovados isoladamente. O fixture PowerShell de ancestralidade PnP distinguiu BOT e UASP em dispositivos simultâneos e recusou uma cadeia cíclica ou desconhecida. Nenhum teste repetiu a implantação virtual do Windows.

Em 21/12/2026, o operador confirmou a inicialização física do Windows 10 Pro x64 em UEFI/GPT no outro computador, reconhecimento de hardware, criação de Admin e Master, instalação automática dos aplicativos previstos exceto Office, fundo verde naval e hosts CloudNexcore correto. O aceite das funções de clonagem, boot e provisionamento básico está registrado. Favoritos, barra, abas, extensões do Chrome e logomarca precisam de correção e nova confirmação no contexto Master. A indisponibilidade do CloudNexcore ocorreu também nas demais estações, sem evidência de falha na entrada hosts. O tempo de provisionamento físico não foi medido pelo operador.

Use o pacote local `0.1.17-04d5f8782f0b-estoque-e85a3f410c1a` de `artifacts/releases`. Após a autorização de instalação, publique-o pelo instalador protegido existente e inicie o executável da pasta de versão 0.1.17. Preserve o atalho operacional da 0.1.16 até o aceite físico.

1. Reserve uma bancada isolada e identifique em leitura o único SSD externo descartável. Registre identidade nativa parcialmente mascarada no relatório, capacidade exata, setores e adaptador. Confirme a proteção do disco da estação. Use a candidata Estoque com os pacotes disponíveis e guarde a 0.1.16 operacional para uso diário. Registre Office, WinRAR, AnyDesk e TeamViewer como pendentes enquanto os arquivos ou licenças estiverem indisponíveis. A autorização da gravação deve identificar este SSD e ocorrer para o selo apresentado pela interface.
2. Em **Criar SSD**, selecione a ISO Windows 10 Pro x64, UEFI/GPT e Master Health Estoque. A imagem de laboratório de 48 GiB demonstra a preparação, mas o destino físico exige tamanho, geometria, firmware e SHA-256 do pacote compatíveis. O aplicativo resolve os artefatos adequados automaticamente. Registre uso de cache, SHA-256 do pacote, SHA-256 do RAW, fase de preparação, início da gravação, bytes transferidos, flush, bytes verificados pelo handle e horário da liberação. Trate mudança de identidade, falha de lock ou divergência na verificação como reprovação.
3. Ejete pelo Windows e instale no computador de destino. Retire mídias de instalação e confirme boot UEFI, disco GPT, EFI/MSR/Windows/Recovery e conclusão do OOBE. Na sessão administrativa inicial, forneça as senhas individuais pedidas e observe o provisionamento disparado pelo próprio Windows. Confirme a conclusão em `%ProgramFiles%\Master Health Estoque\machine-complete.json`.
4. Entre na conta Master. Confira o grupo de cada conta, o fundo e sua restrição somente para Master, Nexcore, favoritos e abas, associações do Chrome e instalação de cada aplicativo incluído no catálogo. Confira o MicroSIP no perfil Master. Para clientes de suporte incluídos, confirme que o fluxo não configurou acesso não supervisionado. Office, WinRAR, AnyDesk, TeamViewer e a arte final do papel de parede podem ser homologados posteriormente.
5. Registre separadamente a duração clique–ejeção, boot–fim do OOBE e primeiro login–conclusão do Estoque, além do total até a validação de Master. A referência Legacy 0.1.16 não tem o mesmo perfil ou firmware. O ganho do motor pode ser avaliado pelas métricas de verificação, com as condições e os volumes de dados explicitados. A releitura integral avançada é uma medição separada.

## Candidata 0.1.21 — independência do hospedeiro

| Cenário | Evidência | Situação |
| --- | --- | --- |
| Windows x64 / Intel | Estação de desenvolvimento Windows 10 Pro build 19045, Intel i5-6500. QEMU 11.1.0 respondeu `qmp_capabilities` e encerrou com código 0 em WHPX e TCG, sem ISO nem disco conectado à VM. | Sonda real de execução, sem nova clonagem. |
| WHPX indisponível/falha, TCG disponível/indisponível | Testes com sonda substituta exercitam seleção e interrupção. | Simulação aprovada. |
| Cache em outro volume/caminho | Testes de diretório padrão, pasta com espaços, rejeição de UNC/relativo e referência de sessão restaurada; reutilização virtual simulada com caminho anterior. | Testes automatizados; movimentação de cache real entre estações pendente. |
| Windows 11 x64 e AMD | APIs e emulação independentes de fabricante; compatibilidade de execução prevista conforme OS/driver. | Sem homologação física nesta etapa. |
| Instalação em máquina sem SDK, dependências e licenças | Runtime `win-x64`, auxiliar, QEMU, firmware, manifesto e instalador na publicação. | Pacote candidato; instalação limpa e inventário de licenças/proveniência pendentes. |
| Hardware de destino | Controles e motor 0.1.20 preservados; USB/SATA UASP e 512/512 têm evidências anteriores. BOT simulado, USB/NVMe condicionado à identidade nativa, 512e e 4Kn detectados e bloqueados. | Sem nova homologação física. |

Não houve gravação física, nova aplicação DISM ou recriação de imagens nesta etapa.
Regressão completa: 187 casos aprovados (179 existentes + 8 novos). Identificador do binário observado: QEMU v11.1.0-12130-ge470268ff4.

## Candidata 0.1.22 — desempenho

A referência física 0.1.18 registra preparo inicial Estoque 1 h 09 min 55 s, validação privilegiada 12 min 55 s, gravação/inspeção/flush 11 min 33 s, verificação 1 min 48 s. O gargalo da origem é o SHA-256 sequencial dos 120,03 GB lógicos, inclusive 108 GB de zeros já comprovados pelo NTFS, além do SHA-256 dos blocos. A 0.1.22 reaproveita a equivalência integral RAW/mapa documentada em diário protegido e exige novamente a conferência dos blocos e das lacunas em leitura antes da primeira escrita. O teste dirigido em leitura com o diário real protegido `fa6ff8196d0f4c61adb02e3ac8715a36.jsonl` confirmou a seleção da prova para o mapa exato do KingFast UEFI Estoque 0.1.18. Diários incompletos, hashes/geometria diferentes, mapas modificados e provas de validação apenas incremental não autorizam a otimização.

| Ensaio | Integral | Otimizado | Escopo |
| --- | ---: | ---: | --- |
| RAW NTFS sintético de 2 GiB, 269.484.032 bytes efetivamente lidos | 11,787 / 12,438 s (média 12,113 s) | 1,362 / 1,357 s (média 1,359 s) | Mesma origem e mapa, ordem integral/mapa/mapa/integral. Redução de 88,8% no tempo de validação. |
| RAW histórico UEFI Estoque de 120.034.123.776 bytes | 775 s (registro físico anterior) | 119,389 s | Leitura atual do arquivo, 11.740.798.976 bytes lidos, 108.293.324.800 bytes comprovados esparsos, 98,34 MB/s; condições distintas, redução observada de 84,6%, sem nova clonagem. |

Evidências locais `artifacts/source-bench-a5e817e14ffc447ea10aeb8ea4efc1c6/source-validation.json`, `artifacts/source-validation-018-estoque-022.json`. SHA-256 exato do mapa histórico `8C14498AEF45AB8F41E538998650E709F42851783FE089D7C7099F591219CA99`; RAW `B87352DC4D9DD7B8F434AD6E2C3CFF3EEFBBC3F431A6E176D7E7C4B18F4A04EB`. Esses resultados medem a validação da origem, não o tempo global nem a taxa USB. A primeira validação sem histórico confiável mantém SHA-256 integral. O pacote Estoque atual pode ter hash diferente do perfil histórico; não se alterou seu conteúdo para o benchmark.

Os testes de preparação virtual simulada confirmam que uma base UEFI básica compacta pode receber o pacote corporativo uma única vez a 48 GiB e então ser expandida; a segunda capacidade pode reutilizar o mestre Estoque sem provisionar novamente. RAW e mapa exatos continuam dispensando DISM, adaptação, exportação e selamento. A redução física no preparo e na gravação permanece sem nova medição.

A decisão de manter uma fila e blocos de 4 MiB segue os ensaios aprovados de [clonagem inteligente](sparse-clone-0.1.16.md), nos quais as combinações de buffers e paralelismo tiveram resultados próximos ou piores. Sem prova universal de zeros em SSD reutilizado, a inspeção das lacunas do destino permanece; o tempo dessa etapa depende da capacidade, mídia e ponte. Métricas separam os dados da imagem, leitura das lacunas, resíduos escritos, flush e releitura posterior. BOT, USB/NVMe, 512e e 4Kn mantêm as limitações 0.1.20; a portabilidade 0.1.21 é preservada.

Regressão completa: 197 testes aprovados (187 anteriores e 10 novos), mais a verificação dirigida do diário protegido real. Nenhuma gravação física, DISM ou reconstrução de imagem Windows foi realizada. Nova homologação física dependerá da autorização do operador.
### Homologação física 0.1.22 — KingFast Legacy · 21/12/2026

O instalador 0.1.22 (`801ee60`) conferiu 1.006 componentes em paralelo às versões instaladas. Pelo botão Criar SSD, o operador confirmou a gravação no KingFast UASP de 120.034.123.776 bytes, ATA final 0012, chave nativa `12093E7E0EB18A6413F6FC72DD69980CFCEAB1119350088B3EA3ECC698D8C599`, setores 512/512, alinhamento 0. Kingston interno identificado como boot/sistema. Windows 10 Pro x64 básico, Legacy/MBR, RAW `98A4D577716093D448B32DA33A89BEE25CE8AA74ED7FC6B180D1A1990EE7F518`, mapa `328F611B324F979CAE0A16EA806ED8C535FAC91CF0814F9D5E93DC8689E80B7E`. O diário protegido anterior `aa102f451ff4405ca4726a79cc2f4348` confirmou a equivalência integral exata. Nenhuma preparação, adaptação, exportação, selamento ou DISM foi repetido.

| Fase | Medição |
| --- | ---: |
| Inspeção ISO (cache) | 0,145 s |
| Localização RAW/mapa | 0,065 s |
| Clique até início da escrita | 3 min 45,8 s |
| Validação da origem | 145,878 s (2 min 26 s) |
| Gravação, inspeção de lacunas e flush | 805,543 s (13 min 26 s) |
| Flush | 0,009 s |
| Verificação pós-flush | 131,784 s (2 min 12 s) |
| Operação total | 1.163,884 s (19 min 24 s) |

Origem: 10.867.703.808 bytes lidos e hashes de todos os blocos aprovados; 109.166.419.968 bytes confirmados esparsos pelo NTFS. O SHA-256 integral previamente comprovado foi reutilizado; a origem foi validada no handle atual. Gravação: 10.867.703.808 bytes de dados, 7.637.721.088 bytes de limpeza de resíduos, total de 18.505.424.896 bytes escritos, velocidade efetiva média de 22,97 MB/s incluindo inspeção de lacunas e flush. A leitura das lacunas no destino totalizou 109.166.419.968 bytes. Pós-flush: 18.505.424.896 bytes relidos e verificados a 140,42 MB/s; 101.528.698.880 bytes confirmados zero antes do flush e preservados, cobrindo os 120.034.123.776 bytes. O auxiliar encerrou e a interface liberou a ejeção. O host ainda apresentou o esquema GPT anterior no inventário imediatamente após encerrar o handle. A inicialização em Legacy no computador de destino permanece pendente; não foi realizada releitura integral após reconexão.

Comparação com as rodadas físicas anteriores (mesmo SSD, conteúdo prévio e perfis distintos):

| Versão/perfil | Clique até escrita | Gravação/flush | Verificação | Total | Escritos |
| --- | ---: | ---: | ---: | ---: | ---: |
| 0.1.16 Legacy básico | 14m26s | 9m57s | 9m18s | 33m41s | 10,88 GB |
| 0.1.18 UEFI Estoque | 14m38s | 11m33s | 1m48s | 27m59s | 11,89 GB |
| 0.1.22 Legacy básico | 3m46s | 13m26s | 2m12s | 19m24s | 18,51 GB |

No comparativo histórico com a 0.1.16 Legacy, a operação total reduziu 42,4%, mesmo com 7,62 GB adicionais escritos por diferenças e resíduos no destino. A comparação de validação de origem isolada com a 0.1.18 Estoque (12m55s) apresenta 81,2% de redução observada, com perfis diferentes. A etapa de gravação aumentou devido a conteúdo anterior distinto e limpeza adicional, portanto a diferença não estabelece regressão isolada do motor. A homologação de desempenho e integridade no handle foi concluída. Os controles físicos e o motor permaneceram ativos sem intervenção adicional. Evidência local `artifacts/masterdeploy-0.1.22-kingfast-legacy.json`; diário protegido `PhysicalTransfers/8e403f74904d45939b8326b41b22b493.jsonl`; métricas do desktop `%LOCALAPPDATA%/MasterDeploy/PhysicalChecks/Transfers/8e403f74904d45939b8326b41b22b493.json`.