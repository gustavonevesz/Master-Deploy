# Prontidão do executor físico 0.1.14

A candidata preserva o gate de gravação. A interface e o canal elevado continuam limitados à preparação virtual e às operações de pré-verificação física em leitura. A sessão, o diário e a releitura física independente foram implementados no núcleo. A integração de um comando de gravação no auxiliar elevado depende da qualificação da ponte e da autorização explícita para a primeira bancada.

## Identidade e sessão

A autorização de uso único vincula o plano, a série, o identificador de armazenamento, a interface, a capacidade exata, o alinhamento, os tamanhos de setor e os hashes do RAW e da imagem aprovada. A verificação usa um handle de metadados aberto em leitura e mantido durante a sessão. Uma falha observada invalida a sessão de forma definitiva. O código revalida também o handle de destino durante as passagens de escrita e releitura. O número observado participa da conferência dentro da sessão e pode ser diferente em uma nova descoberta.

O inventário da estação mostrou o KingFast com 120.034.123.776 bytes, setores 512/512 e série terminada em 9457. A série do nó USB pai termina com toda a série de armazenamento, embora os valores completos sejam diferentes. Essa relação pode decorrer de transformação feita pela ponte. Ela é inconclusiva como prova da origem da identidade. A troca controlada no mesmo adaptador continua sendo o critério de qualificação.

## Diário e releitura

O diário JSONL é criado em mídia protegida. Registra pré-verificação, abertura e bloqueio, intenção antes do primeiro bloco, janelas de até 64 MiB gravadas e sincronizadas no próprio diário antes de serem usadas, flush e desfecho. Em uma falha tratada, registra o prefixo que recebeu confirmação da API e o fim da última tentativa, que pode ter escrito parcialmente. Após perda abrupta do processo, o último registro de janela limita a região potencialmente escrita. Antes de um flush concluído, a confirmação de uma chamada de escrita não comprova persistência na mídia. A sessão interrompida exige inspeção e uma autorização nova.

A releitura imediata usa o mesmo handle após flush e compara todo o conteúdo com a origem. A API de releitura independente revalida a identidade reconectada em uma nova sessão de leitura e calcula o SHA-256 dos bytes lógicos do dispositivo. O uso dessa API não retoma uma gravação nem valida por conta própria que houve desconexão física.

## Primeira homologação

1. Em bancada isolada, conecte apenas o sistema da bancada, a origem da imagem e um SSD descartável. Registre a identidade do SSD, da ponte e da porta, os discos críticos e o selo do RAW. Para a prova da ponte, tenha um segundo SSD descartável identificado.
2. Rode `scripts/Observe-PhysicalAdapter.ps1` com `-HoldCurrentUsb -Seconds 180 -OutputPath <arquivo.json>` em modo de leitura. Capture o estado inicial, retire e reconecte o alvo de forma segura e registre o comportamento do handle original. Troque pelo outro SSD no mesmo adaptador e na mesma porta, somente se o equipamento permitir. Compare os identificadores de armazenamento, o VID/PID e a localização. Se a identidade persistir ao trocar a mídia ou se os dados permanecerem inconclusivos, a ponte fica reprovada para gravação.
3. Após qualificar a ponte e receber autorização explícita para o SSD e o RAW, disponibilize a rota protegida de gravação com consentimento de uso único. Confirme o hash do arquivo de origem, a capacidade e a geometria, preserve os discos críticos e fixe o handle. Em um caso separado, mantenha um volume do alvo ocupado e confirme interrupção antes do primeiro setor. Na rodada de sucesso, bloqueie e desmonte os volumes, escreva e verifique tudo, inclusive zeros sobre um alvo usado, e arquive o diário.
4. Faça um ensaio descartável separado de desconexão durante a escrita e durante a verificação. A sessão deve falhar e encerrar, inclusive se o substituto receber o mesmo número. Confirme que o substituto e os discos críticos conservaram seus dados de controle.
5. Após a rodada bem-sucedida, remova com segurança e reconecte. Identifique novamente o SSD e compare em leitura o SHA-256 da capacidade lógica inteira com o selo. Por último, inicie o SSD no destino Legacy BIOS sem mídia de instalação e registre OOBE e o estado do WinRE.

A candidata escreve inclusive regiões vazias. Uma otimização futura pode avaliar a omissão de escrita apenas após uma leitura que comprove zeros naquela faixa, com exclusividade e verificação integral mantidas. TRIM, ocupação do arquivo esparso e tamanho do QCOW2 não são usados como prova de zeros no SSD reutilizado.
