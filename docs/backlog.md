# Backlog e critérios de aceitação

| Fase | Entrega deste ciclo | Critério pendente |
| --- | --- | --- |
| 0 · Arquitetura | Repositório dedicado, contratos, modelo de ameaças, backlog e matriz | Revisão pela equipe responsável pela homologação |
| 1 · Fundação | Solution, WPF, composição, SQLite versionado, xUnit e simulação distinta | Consolidar telemetria local, políticas de retenção, configurações e trilha de auditoria completa |
| 2 · Identificação | Consulta periódica e manual. Identificação assistida e revalidação sintéticas. Pré-verificação física somente leitura com evidências de boot, sistema, Windows ativo e paginação | Vínculo com caminhos críticos de aplicação/ISO e com o executor durante toda escrita. Notificações nativas e invalidação em leitura implementadas |
| 3 · Diagnóstico | USB/UAS, discos, partições, códigos PnP, fontes indisponíveis e relatório JSON com falhas de leitura e motivos de proteção | SMART quando disponível e validação em outros modelos/controladores. Relatório de sessão inclui notificações e mudanças observadas |
| 4 · ISO | Biblioteca persistente, importação, inspeção de estrutura básica e comparação SHA-256 | Montagem com controle de propriedade e lista real de edições e índices |
| 5 · Planejamento | Dois modos sintéticos, confirmação, histórico, falha, cancelamento e recuperação | Modelos validados de setor/firmware, máquina de estados do processo físico e vínculo comprovado com executor |
| 6 · Instalação direta | Plano e sequência simulados | DISM, BCDBoot, Bootsect e WinRE com verificação de inicialização após instalação no equipamento de destino |
| 7 · Mídia | Plano e sequência simulados. O plano indica cenário de split WIM | Cópia, divisão e verificação da integridade dos arquivos, boot em UEFI/Legacy conforme firmware |
| 8 · Interface | Tela única de preparação, opções avançadas e relatório consolidado | Configurações, acessibilidade e validação com técnicos |
| 9 · Homologação | Matriz inicial, roteiro de publicação e laboratório QEMU para gravação de marcador em discos descartáveis | Revisão, desempenho, cobertura completa, teste em laboratório autorizado e distribuição assinada |

## Roadmap de implantação

1. 0.1.16 · WinRE Legacy aprovado em VM e limpeza seletiva aprovada em faixa física. Criar SSD resolve e reaproveita os artefatos do Windows básico Legacy. A entrega depende da primeira clonagem completa, releitura após reconexão e boot físico até a configuração inicial.
2. UEFI/GPT · Validar como etapa separada depois do aceite de Legacy.
3. Provisionamento · Oferecer Windows Clean e Master Health Corporate. O corporativo terá modos Estoque, com imagem generalizada, e Personalizado, com dados individuais fornecidos antecipadamente quando disponíveis. Ambos compartilham o motor. A identidade visual prevê fundo verde naval e logotipo branco Master Health.
4. Master Deploy Setup · No destino, configurar patrimônio, nome, setor, IPv4/máscara/gateway/DNS, contas locais, Thunderbird, Nextcloud e os demais itens da especificação corporativa. O fluxo é idempotente, retoma após reinicialização e registra o que está pendente e concluído.
5. Sentinela · Última etapa corporativa. O pacote pode estar na imagem offline sem identidade ou credenciais clonadas. O registro ocorre após configurar identidade e rede, por contrato técnico versionado em conjunto com o Sentinela. Prever reassociação autenticada que conserve o histórico e evite duplicidades. Os detalhes de transporte e autenticação pertencem à definição conjunta.
6. Homologação corporativa final · Validar perfis, retomada, auditoria e ciclo de vida em ambiente autorizado.

O marco físico exige aprovação dos controles de armazenamento e evidência de que números e letras reutilizados não redirecionam comandos. Layouts simulados são insumos para homologação. O marco de produção requer o aceite humano documentado dos fluxos reais.
