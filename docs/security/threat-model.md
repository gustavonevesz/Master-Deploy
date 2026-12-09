# Modelo de ameaças de armazenamento

Os ativos incluem discos da estação, dispositivo removível, ISO e caminho de origem, integridade do plano e do histórico, disponibilidade da estação e identidade do técnico. A aplicação recebe entradas do Windows, do hardware, de arquivos locais e do técnico. Aplicações da mesma conta podem alterar dados em seu perfil. Um operador administrativo ou driver comprometido está fora da fronteira de confiança do software.

| Cenário | Controle verificável nesta entrega | Controle necessário antes de escrita real |
| --- | --- | --- |
| Disco interno, de boot ou de sistema listado como alvo | Classificação conservadora. Fluxo físico somente leitura | Cruzar boot e sistema com Windows ativo, paginação, WinRE, volumes críticos, app, diretórios de trabalho e ISO |
| Mesmo número, letra ou série reutilizada | Revisão do inventário e comparação de atributos e partições sob bloqueio na simulação | Resolver caminho e topologia por APIs nativas, analisar colisões e rejeitar destino com evidências insuficientes |
| Substituição entre checagem e uso | A etapa simulada roda com o mesmo bloqueio usado para revalidar | Volume e dispositivo fixados por identidade estável. Provar vínculo durante toda a chamada de terceiros, inclusive perda de conexão e retorno |
| USB genérico ou status contraditório | Falha conservadora na simulação. Diagnóstico exibe fontes observadas | Correlacionar SetupAPI, Storage, PnP e topologia USB. Tratar série do adaptador como sinal auxiliar |
| Plano alterado ou token reutilizado | Emissão de plano imutável, confirmação textual vinculada à instância e consumo único | IPC autenticado, confirmação revalidada no auxiliar e proteção contra replay entre processos |
| ISO inválida ou substituída | A biblioteca inspeciona cabeçalhos básicos e calcula SHA-256 em leitura, com comparação opcional a uma referência | Verificar edições, arquitetura, origem física e fixar a identidade até a execução |
| Falha ao registrar auditoria | O SQLite registra início e etapa antes do efeito simulado. Erros aparecem na interface | Persistência durável confirmada no limite privilegiado e política de retenção, acesso e exportação |
| Cancelamento, falha ou queda | Histórico classifica cancelamento, interrupção e recuperação. Nova execução requer nova autorização | Inspecionar estado físico após interrupção e distinguir etapas canceláveis de etapas que precisam terminar |
| Injeção de comandos e abuso de elevação | Script de leitura incorporado com caminho absoluto e argumentos definidos pela aplicação. UI opera sem elevação solicitada | Auxiliar elevado com lista fechada de operações e parâmetros, binários confiáveis e verificação pós-condição |

Qualquer etapa física deve permanecer bloqueada até que as proteções de identidade, caminhos críticos, privilégios, auditoria e vínculo com a ferramenta sejam demonstradas. As proteções aplicam-se mesmo a discos externos já usados com sucesso.
