# Estratégia de testes e homologação

`dotnet test MasterDeploy.sln -c Release` executa testes de política, planejamento, motor, SQLite, hash, diagnóstico e carregamento da janela WPF em STA. Os testes criam arquivos temporários e observações sintéticas. O processo do Windows que coleta armazenamento fica fora desse caminho.

## Ensaio virtual de Windows 10 Pro x64

Em 10 de dezembro de 2026, o ensaio QEMU aplicou o índice 4 da ISO ao QCOW2 em modo BIOS/MBR. DISM, BCDBoot, Bootsect e BCDEdit retornaram código zero. Os discos virtuais protegido e substituto conservaram o SHA-256. Em 11 de dezembro, o Windows iniciou apenas pelo QCOW2. A emulação por software atingiu 30 minutos na tela “Preparando-se”. Uma tentativa de boot com WHPX registrou `IRQL_NOT_LESS_OR_EQUAL`. A tela de região permanece pendente. Os ensaios mantêm o QCOW2 original e registram as capturas no diretório local de artefatos.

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

Ensaios com escrita física exigem autorização específica, laboratório isolado e discos descartáveis. A versão inicial oferece leitura e simulação e só permite executar automaticamente os cenários dessas modalidades.

## Regressão da pré-verificação física

A suíte usa pequenos metadados WIM sintéticos para cobrir índices variáveis, versões e edições incompatíveis, ambiguidade e limites do XML. Também cobre prazo e consumo único por sessão, o layout de prévia MBR e a troca de SSD com o mesmo modelo, capacidade e número. O teste de canal usa um pipe local e verifica os PIDs e a serialização sem solicitar UAC. A instalação elevada, as ferramentas de escrita em hardware e o boot até OOBE permanecem pendentes.

## Procedimento para a primeira homologação física

A gravação exige autorização posterior para a unidade identificada e uma estação de testes isolada. Use um SSD descartável. Registre capacidade, barramento, identidade, geometria, estado das partições e hashes da imagem preparada. Verifique se a unidade de boot, o Windows ativo, paginação, WinRE, arquivos temporários, ISO e dados do aplicativo estão em outros discos. Registre o inventário dos discos protegidos antes e depois.

Faça primeiro uma passagem exclusivamente de leitura com o auxiliar protegido. Confira aceite e recusa do UAC. Confirme que o selo da imagem RAW corresponde ao plano autorizado, que o destino pode ser bloqueado e desmontado e que o mesmo handle permanecerá associado à unidade. Aborte diante de geometria diferente de 512/512 alinhada ou evidência inconclusiva. Exija autorização explícita antes de abrir a primeira transferência real.

Capture a intenção registrada antes da escrita, resultado da sincronização, verificação dos dados relidos, estado dos discos protegidos e identificação final do SSD. Em uma rodada separada e autorizada, simule a perda do SSD em bancada e confirme a interrupção, a ausência de reabertura automática e a necessidade de nova autorização. No computador de destino, inicialize em Legacy BIOS sem ISO ou pendrive, confirme a tela de região do Windows, verifique WinRE e arquive as evidências.
