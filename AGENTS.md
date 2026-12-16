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

## Segurança

- Nenhum adaptador pode apagar, formatar ou alterar discos internos. Rejeite identidade incompleta, evidência contraditória, condições incertas e autorizações vencidas.
- Mantenha a interface, a política de autorização e qualquer processo privilegiado em fronteiras separadas. Revalide no limite de execução. Preserve o UAC e use verbos tipados da aplicação.
- Proíba comandos arbitrários, credenciais no código, credenciais compartilhadas e exceções à política para contornar falhas.
- Separe simulação e produção. Testes automatizados usam fixtures, fakes e arquivos descartáveis. Proíba formatação de discos físicos no caminho padrão de testes.
- Exija autorização específica para intervenções destrutivas e homologação em hardware real. Documente falhas e riscos residuais.

## Versionamento

- Faça commits locais por entrega após revisão e validação. Preserve trabalho de terceiros. Repositórios remotos e publicação exigem autorização própria.
