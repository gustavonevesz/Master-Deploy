# Manual inicial do técnico

## Dispositivos e diagnóstico

Abra **Dispositivos e diagnóstico**. A listagem é consultada ao iniciar e a cada 12 segundos enquanto a aba está selecionada. Para conferir uma mudança imediatamente, use **Atualizar inventário**. Selecione um disco e confira partições, estado e saúde. Use **Pré-verificar disco** para colher um novo inventário e comparar a identidade do disco selecionado. O diagnóstico protege discos em barramentos internos e usa as marcações do Windows de boot, sistema e as unidades indicadas para Windows ativo e paginação. Exporte o relatório JSON após uma consulta, inclusive quando houver falha. O relatório registra horários, resultado e motivos da última pré-verificação, evidências críticas e falhas de leitura. O JSON de esquema 2 identifica a validade da pré-verificação e inclui até 40 eventos recentes da sessão. Mudanças observadas, notificações do Windows e falhas de inventário exigem nova pré-verificação. Se o SSD voltar, selecione-o e faça uma nova consulta. O modo permanece somente leitura. Os dados ficam onde o técnico escolheu salvá-los.

## ISO

Em **Biblioteca ISO**, o Master Deploy cadastra automaticamente `Windows 10.iso` e `Windows 11.iso` quando encontra esses arquivos em Documentos. Use **Importar ISO…** para cadastrar outra imagem local. A biblioteca guarda o caminho e os resultados da última inspeção em `%LOCALAPPDATA%\MasterDeploy\iso-library.sqlite`. Os arquivos originais continuam em seus locais.

Selecione uma linha e use **Verificar imagem** para ler a estrutura básica de instalação e calcular o SHA-256. Informe uma referência oficial para comparar o resultado. O relatório mostra o sistema de arquivos reconhecido e os cabeçalhos de instalação encontrados. A inspeção de edições e a validação de inicialização são etapas futuras.

## Simulação

Abra **Preparar em simulação**. Capture o inventário enquanto o SSD virtual está desconectado. Conecte o SSD virtual, escolha imagem, modalidade e firmware e clique em **Gerar plano**. Confira modelo, capacidade, partições, procedimento e código. Digite o código e execute. Para ensaiar falha, selecione **Injetar falha ao formatar**. É possível desconectar o dispositivo virtual durante uma simulação para testar a interrupção por mudança do alvo. O **Histórico simulado** mostra as etapas registradas e o estado resultante.

## Distribuição de desenvolvimento

```powershell
dotnet publish src/MasterDeploy.Desktop -c Release -r win-x64 --self-contained true -p:NuGetLockFilePath=obj/packages.publish.lock.json -o artifacts/win-x64
```

Copie a pasta publicada para um percurso local gravável para a equipe de distribuição e execute `MasterDeploy.Desktop.exe` sem elevação. Para atualizar a cópia portátil, encerre a aplicação antes de substituir a pasta do programa. Para removê-la, encerre e remova a pasta publicada. O histórico do perfil é separado dos binários. Preserve ou remova esse histórico conforme a política aplicável. Assinatura corporativa, instalador e desinstalação gerenciada são itens da fase de distribuição.
