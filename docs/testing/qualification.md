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

## Procedimento para a primeira homologação física

A gravação exige autorização posterior para a unidade identificada e uma estação de testes isolada. Use um SSD descartável. Registre capacidade, barramento, identidade, geometria, estado das partições e hashes da imagem preparada. Verifique se a unidade de boot, o Windows ativo, paginação, WinRE, arquivos temporários, ISO e dados do aplicativo estão em outros discos. Registre o inventário dos discos protegidos antes e depois.

Faça primeiro uma passagem exclusivamente de leitura com o auxiliar protegido. Confira aceite e recusa do UAC. Confirme que o selo da imagem RAW corresponde ao plano autorizado. Interrompa diante de geometria diferente de 512/512 alinhada ou evidência inconclusiva. Em uma sessão de escrita explicitamente autorizada, confira a identidade no handle de gravação. Valide as extensões de cada volume, bloqueie e desmonte os volumes do destino e mantenha os handles até terminar a verificação. Se falhar qualquer etapa, encerre antes da primeira escrita.

Capture a intenção registrada antes da escrita, resultado da sincronização, verificação dos dados relidos, estado dos discos protegidos e identificação final do SSD. Em uma rodada separada e autorizada, simule a perda do SSD em bancada e confirme a interrupção, a ausência de reabertura automática e a necessidade de nova autorização. No computador de destino, inicialize em Legacy BIOS sem ISO ou pendrive, confirme a tela de região do Windows, verifique WinRE e arquive as evidências.
