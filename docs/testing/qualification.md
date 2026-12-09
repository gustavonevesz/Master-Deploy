# Estratégia de testes e homologação

`dotnet test MasterDeploy.sln -c Release` executa testes de política, planejamento, motor, SQLite, hash, diagnóstico e carregamento da janela WPF em STA. Os testes criam arquivos temporários e observações sintéticas. O processo do Windows que coleta armazenamento fica fora desse caminho.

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
