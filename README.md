# Master Deploy

Aplicação desktop local para a equipe de TI da Master Health. A versão 0.1.8 reúne a seleção de SSD, ISO e modo de inicialização em uma tela com o tema escuro Fluent do WPF.

| Recurso | Estado |
| --- | --- |
| Dispositivos | Detecção automática de SSD USB, inventário de discos e atualização manual |
| Diagnóstico | Relatório JSON único com inventário, pré-verificação, ocorrências e histórico simulado |
| ISO | Biblioteca local, importação por caminho, verificação da estrutura básica e comparação SHA-256. Montagem e leitura de edições estão pendentes |
| Preparação | Identificação assistida, plano, confirmação e execução de duas modalidades em simulação |
| Histórico | Eventos persistidos em SQLite, com identificação de simulação interrompida após reiniciar |
| Preparação física | Bloqueada por arquitetura nesta versão. A entrega para produção depende dos marcos e da homologação |

## Compilar e executar

Use Windows x64 em versão suportada pelo .NET e SDK .NET 10. O SDK mínimo do repositório está em [global.json](global.json). Verifique a edição, o ciclo de vida e a cobertura de atualizações da estação. O sistema que executa a ferramenta e o Windows que será instalado são decisões distintas. [Matriz do .NET para Windows](https://learn.microsoft.com/dotnet/core/install/windows)

```powershell
dotnet restore MasterDeploy.sln --locked-mode
dotnet build MasterDeploy.sln -c Release --no-restore
dotnet test MasterDeploy.sln -c Release --no-build
dotnet run --project src/MasterDeploy.Desktop -c Release --no-build
```

A restauração pode precisar de acesso ao NuGet. Os fluxos desta versão usam arquivos e serviços locais do Windows durante a execução. Abra com uma conta padrão. O histórico de simulação fica em `%LOCALAPPDATA%\MasterDeploy\simulation.sqlite`.

- [Manual do técnico e publicação](docs/operations/technician.md)
- [Arquitetura, decisões e contratos](docs/architecture/foundation.md)
- [Modelo de ameaças](docs/security/threat-model.md)
- [Backlog e critérios de aceitação](docs/backlog.md)
- [Matriz de homologação](docs/testing/qualification.md)
- [Laboratório de armazenamento em máquina virtual](lab/README.md)
