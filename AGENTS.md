# Instruções do Master Deploy

## Desenvolvimento

- Trabalhe em fases incrementais. Leia a arquitetura, o modelo de ameaças e o backlog antes de mudar os contratos.
- Reutilize implementações existentes. Evite código morto, dependências abandonadas ou incompatíveis e funcionalidades fictícias. Valide contratos entre módulos.
- Preserve os comportamentos aprovados. Crie testes de regressão para falhas corrigidas, atualize as decisões arquiteturais e revise build, testes e diff antes do commit.
- Informe erros, resultados observados, limitações e fase efetivamente validada. Identifique toda execução sintética como simulação.
- Use migrações versionadas para SQLite, com integridade transacional e compatibilidade com históricos anteriores.

## Segurança

- Nenhum adaptador pode apagar, formatar ou alterar discos internos. Rejeite identidade incompleta, evidência contraditória, condições incertas e autorizações vencidas.
- Mantenha a interface, a política de autorização e qualquer processo privilegiado em fronteiras separadas. Revalide no limite de execução. Preserve o UAC e use verbos tipados da aplicação.
- Proíba comandos arbitrários, credenciais no código, credenciais compartilhadas e exceções à política para contornar falhas.
- Separe simulação e produção. Testes automatizados usam fixtures, fakes e arquivos descartáveis. Proíba formatação de discos físicos no caminho padrão de testes.
- Exija autorização específica para intervenções destrutivas e homologação em hardware real. Documente falhas e riscos residuais.

## Versionamento

- Faça commits locais por entrega após revisão e validação. Preserve trabalho de terceiros. Repositórios remotos e publicação exigem autorização própria.
