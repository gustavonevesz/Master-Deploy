# Prontidão da candidata 0.1.15

O caminho **Criar SSD** usa o executor protegido para o perfil Windows 10 Pro x64 em Legacy BIOS/MBR. A seleção de um RAW existente com selo adjacente dispensa qualquer etapa de preparação de imagem. O auxiliar revalida a ISO selecionada e o selo, confirma a proteção dos discos, mantém o handle aberto antes de emitir a autorização, compara o SHA-256 integral do RAW antes de escrever e registra a operação em `%ProgramFiles%\Master Deploy\PhysicalTransfers`. A releitura após reconexão está disponível no mesmo processo da interface depois de uma transferência concluída. O diário persistente conserva a identidade e o hash para diagnóstico quando a interface for encerrada.

## Identidade da mídia e sessão

- O inventário identifica e localiza dinamicamente os discos. A aplicação continua aceitando como alvos somente os externos USB que passam pelas proteções de boot, sistema, recuperação, paginação, volumes e caminhos críticos. Ambiguidades no inventário continuam bloqueando a operação.
- O auxiliar consulta ATA IDENTIFY via SAT de 16 ou 12 bytes. Também pode consultar ATA ou NVMe por propriedades do Windows, quando o driver oferece esse caminho. Para NVMe, a série do controlador só é aceita quando ele relata um único namespace. A rota NVMe tem cobertura de parser, com validação física pendente.
- A identidade usa a série ATA ou o WWN nativo quando disponível. O modelo ATA delimita o escopo da série. O código não contém uma lista de modelos, marcas, capacidades de SSD ou séries aprovadas. A série SCSI, VPD, capacidade, número do disco e PnP mantêm seus papéis de descoberta e proteção. Eles não geram a autorização.
- A fonte de identidade fica fixada durante a sessão. O mesmo handle é monitorado por `CM_Register_Notification`, usado para confirmar a identidade, gravar, executar flush e reler. Pedido de remoção, remoção pendente, remoção concluída ou divergência invalida a sessão e cancela novos passos. O retorno da unidade exige nova autorização. Uma operação em curso pode ter alterado parte da janela registrada no diário. O auxiliar não reabre automaticamente o alvo.
- O UAC permite a consulta privilegiada. A confirmação posterior tem resposta inicial **Não** e vínculo independente com a sessão, a identidade da mídia, a geometria exata e os hashes. Uma trava exclusiva na instalação protegida serializa transferências físicas.

## Evidências

- O teste físico anterior na mesma ponte reconheceu o KingFast e o Kingston por séries ATA diferentes, embora os identificadores SCSI coincidissem. O KingFast recuperou a identidade ATA após a reconexão. [Investigação da 0.1.14](physical-identity-0.1.14.md)
- O teste de bancada desta entrega reconheceu dois WALRAM por SAT, ambos com a série SCSI terminada em `9457`. As séries ATA terminaram em `1904` e `0843`. Os dispositivos verificados têm capacidades diferentes, com 128.035.676.160 e 120.034.123.776 bytes. O caso de discos com mesmo modelo e capacidade, descritores SCSI iguais e séries ATA distintas foi validado com dispositivos sintéticos na suíte.
- O RAW Legacy existente de 120.034.123.776 bytes permanece com o selo SHA-256 anteriormente verificado `98A4D577716093D448B32DA33A89BEE25CE8AA74ED7FC6B180D1A1990EE7F518`. O DISM, a adaptação e a exportação não foram executados nesta entrega.

## Primeira gravação real

1. Instalar a versão candidata em Arquivos de Programas na bancada. Manter somente a estação, a mídia de origem ou armazenamento protegido e o SSD descartável. Reconhecer o KingFast pela série ATA apresentada pelo auxiliar, não pelo número observado. Conferir capacidade exata, setores e o RAW indicado acima. Revalidar em leitura antes da rodada de gravação.
2. Confirmar em uma rodada de leitura que perda e retorno da conexão invalidam o handle original. Na rodada com autorização destrutiva específica, provar em um SSD descartável que um volume ocupado impede a primeira escrita. Validar também o cancelamento por remoção e a ausência de reabertura automática. Conferir o diário e os discos excluídos da operação.
3. Em uma sessão nova, escolher Windows 10, Legacy e instalação direta, selecionar **Criar SSD** e apontar para `sectors.raw` com `sectors.json` ao lado. Conferir a identidade da mídia, os bytes e o SHA-256 no segundo aviso antes de confirmar. Arquivar o diário da escrita integral, inclusive setores zerados, flush e releitura.
4. Remover com segurança e reconectar o SSD. Selecioná-lo novamente e acionar **Verificar SSD gravado** na mesma janela. Conferir o SHA-256 de todos os setores por um novo handle, em uma operação exclusivamente de leitura. Inicializar o SSD em Legacy no computador de destino, sem mídia de instalação, até a OOBE.

O comportamento de bloqueio de volumes, escrita, flush e releitura no hardware ainda é parte da homologação. A execução de bancada conserva a exigência de autorização expressa. [Notificações nativas do Windows](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/registering-for-notification-of-device-interface-arrival-and-device-removal)
