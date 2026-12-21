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
- Desenvolva para outras estações Windows compatíveis. Descubra dinamicamente SSDs SATA e NVMe, adaptadores, capacidades, geometria, volumes críticos e caminhos locais. Evite dependências de fabricantes, modelos, números de disco, séries e caminhos da estação de desenvolvimento. A compatibilidade de identificação do adaptador e as proteções dos discos críticos continuam obrigatórias.
- Mantenha o motor de implantação escalável e independente dos perfis corporativos. Reutilize imagens e cache por perfil compatível. Planeje instalação autossuficiente, backup, restauração, migração do ambiente e distribuição pública com licenças e integridade adequadas. Registre as lacunas na arquitetura existente e trate-as por etapas, preservando a entrega operacional.
- Consolidação 0.1.17 em 18/12/2026: regressão de 161 testes aprovada, preparação Estoque UEFI, conclusão do provisionamento automático e MicroSIP na primeira sessão Master validados em VM. Evidências em [Master Health Estoque](docs/operations/master-health-estoque.md). Mantenha a 0.1.16 instalada até aceite físico da candidata. Office, WinRAR, AnyDesk e TeamViewer podem permanecer pendentes de pacote/licença e não impedem homologar as funções disponíveis. Sentinela fica fora desta entrega.
- Continuidade 0.1.18: expansão UEFI integrada, exportação esparsa em uma passagem, prova de lacunas NTFS no handle de origem e RAW Estoque de 480 GB selado. Regressão de 167 testes aprovada. Preserve a 0.1.16 operacional e as imagens aprovadas. A homologação física exige reconectar e confirmar por identidade nativa o Kingston previsto. Evidências em [Qualificação](docs/testing/qualification.md).
- Aceite físico em 21/12/2026: operador confirmou boot UEFI/GPT do KingFast 120 GB, detecção do hardware, provisionamento dos aplicativos previstos salvo Office, contas Admin/Master, fundo verde naval e hosts CloudNexcore correto. A indisponibilidade do serviço ocorreu também nas demais estações. Preserve hosts e o motor aprovado. A 0.1.19 mantém o reparo independente da identidade visual, sem regravar SSDs. Evidências em [Estoque](docs/operations/master-health-estoque.md).
- Divisão de responsabilidades aprovada: Master Deploy faz implantação e provisionamento inicial offline, incluindo Chrome e aplicativos básicos, hosts, Admin/Master e identidade visual. Master Setup será aplicativo independente, em outro repositório, responsável pela finalização após conexão à internet, inclusive favoritos, abas iniciais, atualizações do Chrome e instalação licenciada do Office. A empresa não utiliza extensões corporativas do Chrome. Sentinela permanece independente. Preserve os artefatos selados e não regrave SSDs para essa mudança.
- Identidade visual Estoque aprovada: papel de parede verde premium com frase dourada “Nascidos para brilhar” e fotos de conta com logomarca branca em verde (Master) e preto (Admin). Preserve os arquivos de `assets/stock` na publicação e no reparo independente. O bloqueio de troca do fundo permanece restrito à conta Master.
- Candidata 0.1.20: independência de hardware mediante inventário completo, transporte USB observado por ancestralidade PnP, diagnóstico de geometria e identidade nativa. A ausência de alias da ponte permite somente avançar à pré-verificação até comprovar a mídia pelo handle; mantenha o bloqueio de colisões e a proteção dos discos internos. Não habilite gravação de geometrias ou interfaces sem validação. Consulte a matriz em [Qualificação](docs/testing/qualification.md).

- Candidata 0.1.21: resolva executáveis e dados por diretórios especiais do Windows e cache configurável por perfil, valide o volume antes de usar, preserve a identificação por handle da origem RAW e selecione WHPX somente após sondagem do QEMU, com TCG como alternativa. Distribua runtime e instalador juntos; licenças, proveniência e homologação por estação continuam critérios de publicação. Preserve selos e topologia do cache ao migrar; não dependa de SDK, Visual Studio, caminhos de laboratório ou nomes de usuários. Consulte o manual e a matriz de qualificação.

- Candidata 0.1.22: reutilize prova integral anterior somente de diário privilegiado com ACL verificada, mesma geometria, SHA-256 RAW e hash exato do mapa. Revalide todos os blocos e as lacunas da origem no handle atual; sem prova confiável, execute a conferência integral. Preserve a fila única, a limpeza comprovada de resíduos no destino e o flush. Registre métricas de cada fase e compare em condições equivalentes. Consulte a matriz de qualificação.

## Segurança

- Nenhum adaptador pode apagar, formatar ou alterar discos internos. Rejeite identidade incompleta, evidência contraditória, condições incertas e autorizações vencidas.
- Mantenha a interface, a política de autorização e qualquer processo privilegiado em fronteiras separadas. Revalide no limite de execução. Preserve o UAC e use verbos tipados da aplicação.
- Proíba comandos arbitrários, credenciais no código, credenciais compartilhadas e exceções à política para contornar falhas.
- Separe simulação e produção. Testes automatizados usam fixtures, fakes e arquivos descartáveis. Proíba formatação de discos físicos no caminho padrão de testes.
- Exija autorização específica para intervenções destrutivas e homologação em hardware real. Documente falhas e riscos residuais.

## Versionamento

- Faça commits locais por entrega após revisão e validação. Preserve trabalho de terceiros. Repositórios remotos e publicação exigem autorização própria.
