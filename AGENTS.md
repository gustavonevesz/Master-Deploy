# Instruções do Master Deploy

## Desenvolvimento

- Trabalhe em fases incrementais. Leia a arquitetura, o modelo de ameaças e o backlog antes de mudar os contratos.
- Reutilize implementações existentes. Evite código morto, dependências abandonadas ou incompatíveis e funcionalidades fictícias. Valide contratos entre módulos.
- Preserve os comportamentos aprovados. Crie testes de regressão para falhas corrigidas, atualize as decisões arquiteturais e revise build, testes e diff antes do commit.
- Informe erros, resultados observados, limitações e fase efetivamente validada. Identifique toda execução sintética como simulação.
- Use migrações versionadas para SQLite, com integridade transacional e compatibilidade com históricos anteriores.

## Engenharia e validação

- Preserve os módulos e contratos de Clean Architecture. Aplique SOLID, DRY e KISS de forma pragmática. Reutilize componentes e corrija a causa das falhas.
- Aprofunde a análise de integridade, segurança, concorrência e algoritmos críticos. Nas demais tarefas, use esforço proporcional e leia primeiro os arquivos responsáveis.
- Retome processos e evidências existentes. Automatize passos determinísticos, acompanhe operações longas por marcos, limite a saída dos comandos e pesquise externamente quando necessário.
- Priorize o fluxo operacional completo e o menor conjunto de mudanças que preserve a segurança e a qualidade. Evite novos ciclos de análise quando o próximo passo já estiver aprovado. Reaproveite artefatos, testes e medições válidos.
- Use buscas e saídas focadas no contrato alterado. Rode testes direcionados durante a implementação e a regressão no marco de publicação. Documente o resultado, o limite observado e a ação necessária em caso de bloqueio.
- Use testes focados durante o desenvolvimento e regressão completa antes da entrega ou após alterações críticas. Registre decisões, estado, roadmap e benchmarks nos documentos existentes, com evidência e limites explícitos.
- Ao retomar uma homologação, confira processos, Git, imagem e registros persistentes antes de reiniciar. Prefira logs estruturados e marcos de execução a capturas repetitivas. Preserve o estado da VM e reutilize o OOBE concluído.
- Consolidação 0.1.17 em 18/12/2026: regressão de 161 testes aprovada, preparação Estoque UEFI, conclusão do provisionamento automático e MicroSIP na primeira sessão Master validados em VM. Evidências em [Master Health Estoque](docs/operations/master-health-estoque.md). Mantenha a 0.1.16 instalada até aceite físico da candidata. Office, WinRAR, AnyDesk e TeamViewer podem permanecer pendentes de pacote/licença e não impedem homologar as funções disponíveis. Sentinela fica fora desta entrega.

## Segurança

- Nenhum adaptador pode apagar, formatar ou alterar discos internos. Rejeite identidade incompleta, evidência contraditória, condições incertas e autorizações vencidas.
- Mantenha a interface, a política de autorização e qualquer processo privilegiado em fronteiras separadas. Revalide no limite de execução. Preserve o UAC e use verbos tipados da aplicação.
- Proíba comandos arbitrários, credenciais no código, credenciais compartilhadas e exceções à política para contornar falhas.
- Separe simulação e produção. Testes automatizados usam fixtures, fakes e arquivos descartáveis. Proíba formatação de discos físicos no caminho padrão de testes.
- Exija autorização específica para intervenções destrutivas e homologação em hardware real. Documente falhas e riscos residuais.

## Versionamento

- Faça commits locais por entrega após revisão e validação. Preserve trabalho de terceiros. Repositórios remotos e publicação exigem autorização própria.
