# Configuração, desenvolvimento local e Railway

Este guia mostra como configurar e executar a API FinanceBot localmente e no Railway, registrar o webhook e diagnosticar falhas de entrega.

As instruções refletem o código atual. Os exemplos usam marcadores; mantenha valores reais nos User Secrets, nas variáveis do Railway ou em um gerenciador de segredos. Para a primeira publicação da versão que exige o secret, siga a ordem de ativação abaixo.

## Pré-requisitos

- .NET 8 SDK
- PostgreSQL
- Um bot criado com o `@BotFather` no Telegram
- `cloudflared` ou `ngrok` para expor a API local ao Telegram

O perfil local da API usa `http://localhost:5000` e `https://localhost:5001` e define os ambientes `Development` (`src/FinanceBot.Api/Properties/launchSettings.json`).

## Configurar credenciais

A API carrega User Secrets no ambiente de desenvolvimento. Configure os valores no projeto da API; não coloque credenciais em arquivos versionados.

```powershell
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Database=financebot;Username=postgres;Password=SUA_SENHA" --project src/FinanceBot.Api
dotnet user-secrets set "Telegram:BotToken" "SEU_TOKEN" --project src/FinanceBot.Api
dotnet user-secrets set "Telegram:WebhookSecret" "<WEBHOOK_SECRET>" --project src/FinanceBot.Api
dotnet user-secrets set "Telegram:AllowedChatIds:0" "SEU_CHAT_ID" --project src/FinanceBot.Api
dotnet user-secrets set "Ai:ApiKey" "<GEMINI_API_KEY>" --project src/FinanceBot.Api
```

Para permitir mais de um chat, configure índices adicionais: `Telegram:AllowedChatIds:1`, `Telegram:AllowedChatIds:2` e assim por diante. O webhook ignora mensagens de chats que não estejam nessa lista.

O token é obtido com o `@BotFather`. O chat ID deve ser o identificador numérico do chat autorizado. Para conferir os secrets cadastrados, use `dotnet user-secrets list --project src/FinanceBot.Api`; não compartilhe a saída, pois ela contém credenciais.

A aplicação exige `ConnectionStrings:DefaultConnection`, `Telegram:BotToken` não vazio, `Telegram:WebhookSecret` válido e pelo menos um `Telegram:AllowedChatIds`. O secret deve ser diferente do token e conter de 1 a 256 letras ASCII, dígitos, `_` ou `-`. Veja a geração e entrada protegida adiante. A validação identifica as chaves sem imprimir valores e ocorre antes de acessar o banco; não consulta o Telegram. O PostgreSQL precisa estar acessível para concluir a inicialização.

A configuração usa os provedores padrão do ASP.NET Core: User Secrets apenas em Development e variáveis de ambiente com precedência sobre eles. Em produção, use as variáveis do serviço; não há carregamento adicional de User Secrets.

## Executar a API

Na raiz do repositório:

```powershell
dotnet run --project src/FinanceBot.Api
```

Durante cada inicialização, a API verifica as migrations quando o banco é relacional e aplica apenas as pendentes. As migrations já registradas no banco não são reaplicadas. Se o PostgreSQL responder `57P03` durante esse passo, a API faz até quatro tentativas, esperando 2, 4 e 8 segundos entre elas. São até 14 segundos de espera, além do tempo das operações. Outros erros falham imediatamente; se as tentativas se esgotarem, a API registra a falha e não termina de iniciar. O retry se limita ao startup e não exige novas variáveis ou secrets.

A migration `AddGlobalModelSelection` acrescenta apenas a tabela `model_selection` e a seleção inicial `gemini-3.8-flash`. A escolha passa a ser mantida por `/model`, é compartilhada entre os chats autorizados e não é sobrescrita em reinícios. Não há nova credencial ou variável para esse comando, que não chama Gemini. As tabelas e os mapeamentos de compras e limites permanecem preservados.

O endpoint de saúde local fica em `http://localhost:5000/health`. Ele retorna `ok` quando a API está atendendo, mas não testa a conexão com o banco a cada chamada.

## Configurar consultas Gemini

`/ai` usa `Ai:ApiKey` (variável `Ai__ApiKey`) e o modelo global de `/model`. A chave é enviada em header ao endpoint Gemini, sem loggers HTTP automáticos. A configuração de IA é independente dos comandos antigos: sem chave, uma tentativa de `/ai` falha com aviso operacional quando ainda há tempo. A API não verifica a chave nem chama o provedor na inicialização. Use uma conta configurada para a modalidade gratuita; esta implementação não habilita cobrança nem muda automaticamente de modelo. Antes da liberação, verifique manualmente ferramentas, disponibilidade gratuita, qualidade, concisão e latência de cada modelo na conta. Os testes automatizados não fazem essas chamadas.

Opções técnicas, sem comandos novos:

| Chave (variável de ambiente) | Padrão e limites |
|---|---|
| `Ai:TimeoutSeconds` (`Ai__TimeoutSeconds`) | 60; inteiro de 1 a 3600, prazo total desde aceitação, incluindo fila e envio |
| `Ai:QueueCapacity` (`Ai__QueueCapacity`) | 64 trabalhos aguardando; 1 a 4096; um worker por instância |
| `Ai:DeduplicationCapacity` (`Ai__DeduplicationCapacity`) | 4096 updates reconhecíveis; 1 a 100000 |
| `Ai:DeduplicationMinutes` (`Ai__DeduplicationMinutes`) | 10 minutos; 1 a 1440; entradas antigas também saem ao atingir a capacidade |

Fila cheia não aceita a tentativa e retorna aviso. Reinícios perdem trabalhos, histórico transitório e deduplicação. Não há retomada ou garantia de entrega; o timeout cancela o trabalho e não inicia envio depois do prazo. Um envio já aceito pelo Telegram não pode ser recolhido. O cliente Gemini limita cada requisição e resposta a 1 MiB: exceder o orçamento encerra a tentativa explicitamente, sem truncar ou apresentar amostra como total. Não há retry ou fallback.

## Configuração de fotos de notas (#22–#25)

A extração reutiliza `Ai:ApiKey` / `Ai__ApiKey` e a seleção global persistida de `/model`. Não há segunda chave, seleção por chat, migration ou acesso ao provedor na inicialização. A modalidade gratuita é uma escolha da conta; o código não habilita faturamento nem contorna cota com outro modelo. Antes da liberação da feature completa (#22–#25), é necessário verificar manualmente acesso e compatibilidade de imagem/JSON dos quatro modelos do catálogo e avaliar notas representativas/latência. Isso não foi executado nesta entrega; os testes usam apenas HTTP simulado.

| Chave (prefixo de ambiente `Invoice__`) | Padrão |
|---|---|
| `Invoice:PreparationTimeoutSeconds` | 60 segundos para seleção, arquivo, extração e validação (1–3600) |
| `Invoice:PersistenceTimeoutSeconds` | 30 segundos próprios para o lote (1–3600), independentes da preparação |
| `Invoice:DeliveryTimeoutSeconds` | 5 segundos para todo o relatório (1–60), independentes da requisição e da preparação |
| `Invoice:MaximumImageBytes` | 10485760 (10 MiB); máximo configurável 20 MiB |
| `Invoice:MaximumRequestBytes` | 16777216 (16 MiB); máximo configurável 32 MiB, inclui expansão base64 e JSON |
| `Invoice:MaximumResponseBytes` | 1048576 (1 MiB); máximo configurável 10 MiB |
| `Invoice:MaximumItems` | 300 linhas; máximo configurável 3000 |

As opções exigem limites positivos e são validadas localmente antes de resolver o banco/migrations, sem chamadas Gemini. O download recusa tamanho declarado/real excessivo e formatos diferentes de JPEG/PNG antes da inferência. O corpo JSON completo da requisição inline também é limitado; nada é truncado silenciosamente. Imagem e resposta são transitórias em memória, sem Files API ou cópias em disco. Os novos clientes HTTP removem loggers automáticos para proteger URLs com token, chave, imagem e corpos. O orçamento do cliente de consultas `/ai` permanece 1 MiB por requisição/resposta.

Fotos não criam um comando textual novo. A lista de `/setcommands` abaixo continua correspondendo aos oito comandos do router; `/info` explica o envio com legenda, rejeições, conferência, avaliação financeira e a conferência manual após silêncio/commit incerto, com modelos derivados do catálogo. Atualizações do menu do BotFather e qualquer deploy continuam manuais. As quatro fatias usam a mesma configuração e operação de lote, sem histórico, tabela, preferência ou confirmação nova. Não há opção ou estado persistido adicional para alertas: são preparados uma vez depois do commit, e uma falha acessória preserva a confirmação.

`PersistenceTimeoutSeconds` controla o token da operação de lote inteira, independente do prazo da preparação. Ele não amplia o timeout de comando do Npgsql/da conexão, cuja configuração foi preservada; um limite do provedor pode encerrar antes. Timeout ou cancelamento durante commit produz resultado incerto quando não há prova de rollback. Preparação expirada não inicia gravação nem usa resposta tardia. Nenhuma etapa repete chamada, troca modelo ou usa cobrança paga automaticamente.

O relatório de uma foto processada tem seu próprio prazo de entrega, iniciado depois de preparar a apresentação e compartilhado por todas as partes. Ele respeita o encerramento da aplicação, mas não herda o cancelamento da conexão do webhook: uma requisição interrompida ainda permite uma tentativa de aviso, se o processo continuar ativo. O endpoint aguarda esse envio, sem tarefa em background, fila ou retry. Ao vencer o prazo, falhar uma parte ou encerrar a aplicação, não inicia outra parte nem repete o lote. Isso não garante entrega, e um envio já aceito pelo Telegram não pode ser recolhido. O padrão de 60 segundos da preparação foi mantido; não se atribui ao Railway um timeout externo sem evidência adicional.

Os diagnósticos de fotos diferenciam cota (HTTP 429), chave/acesso (401/403), bloqueio, conteúdo vazio, protocolo/JSON inválido, limites, transporte e banco. Chave ausente orienta `Ai__ApiKey`; modelos só são trocados manualmente por `/model`. Uma falha de envio encerra as partes restantes, sem prometer aviso ou repetir despesas. Confira `/listar` antes de reenviar: reentregar o mesmo update ou enviar novamente a mesma imagem pode registrar outro lote.

## Expor o webhook localmente

O Telegram precisa acessar uma URL pública HTTPS. Mantenha a API em execução e abra outro terminal.

Com Cloudflare Tunnel:

```powershell
cloudflared tunnel --url http://localhost:5000
```

Ou, com ngrok já instalado e autenticado:

```powershell
ngrok http 5000
```

Copie a URL HTTPS gerada pelo túnel. Túneis temporários podem gerar uma URL diferente ao reiniciar.

## Registrar e conferir o webhook

No BotFather, crie o bot e use `/setcommands` para exibir os comandos disponíveis na interface do Telegram. O menu corresponde ao router atual:

```text
start - Iniciar o bot
compra - Registrar uma despesa
listar - Consultar despesas
deletar - Remover uma despesa pelo ID
limite - Consultar ou definir limite por categoria
model - Consultar ou trocar o modelo global de IA
ai - Consultar despesas e comparar ciclos com IA e avisos de falha
info - Exibir ajuda
```

Consulte [commands.md](commands.md) para formatos e exemplos.

O caminho final precisa ser `/telegram/webhook`. Use o exemplo PowerShell abaixo tanto para o túnel local quanto para o domínio público do Railway. Informe apenas a URL base HTTPS, sem esse caminho.

Informe o mesmo WebhookSecret configurado na API de destino. O token do bot e o WebhookSecret são credenciais distintas. Na ativação inicial em produção, registre o secret enquanto a versão antiga ainda está em execução, seguindo o roteiro abaixo.

As entradas protegidas evitam inserir credenciais como literais no histórico de comandos ou em URLs no navegador. Execute em uma sessão privada, sem registrar transcrições; os valores existirão em memória durante as chamadas.

```powershell
$telegramBotToken = [System.Net.NetworkCredential]::new(
    '', (Read-Host 'Token do bot' -AsSecureString)).Password
$telegramWebhookSecret = [System.Net.NetworkCredential]::new(
    '', (Read-Host 'WebhookSecret configurado na API' -AsSecureString)).Password
$financeBotPublicUrl = (Read-Host 'URL HTTPS publica, sem /telegram/webhook').Trim().TrimEnd('/')

try {
    if ($telegramWebhookSecret -cnotmatch '\A[A-Za-z0-9_-]{1,256}\z') {
        throw 'WebhookSecret invalido.'
    }
    $webhookParameters = @{
        url = "$financeBotPublicUrl/telegram/webhook"
        secret_token = $telegramWebhookSecret
    }

    $webhookRegistration = Invoke-RestMethod -Method Post `
        -Uri "https://api.telegram.org/bot$telegramBotToken/setWebhook" `
        -Body $webhookParameters -ErrorAction Stop

    if (-not $webhookRegistration.ok -or -not $webhookRegistration.result) {
        throw 'Registro recusado.'
    }

    $webhookInfo = Invoke-RestMethod -Method Get `
        -Uri "https://api.telegram.org/bot$telegramBotToken/getWebhookInfo" `
        -ErrorAction Stop

    if (-not $webhookInfo.ok) {
        throw 'Consulta recusada.'
    }

    $webhookInfo.result | Select-Object `
        url, pending_update_count, last_error_date, last_error_message
}
catch {
    Write-Warning 'Falha ao registrar ou consultar o webhook. Confira URL, credenciais e rede; a excecao bruta pode conter o token.'
}
finally {
    Remove-Variable telegramBotToken, telegramWebhookSecret, webhookParameters `
        -ErrorAction SilentlyContinue
}
```

Confirme que `url` aponta para o ambiente desejado. `pending_update_count` informa a fila; `last_error_date` e `last_error_message` podem se referir a uma falha anterior. Envie `/start` de um chat autorizado e confira a resposta e os logs da API. Para consultar novamente sem alterar o registro, execute apenas a chamada a `getWebhookInfo` com o token disponível na sessão.

`getWebhookInfo` não revela o secret registrado. A correspondência é verificada pela entrega de uma mensagem. Um redeploy com a mesma URL e secret não exige novo registro; mudar a URL ou o secret exige atualizar `setWebhook`. O exemplo mantém as atualizações pendentes; `drop_pending_updates=true` as descartaria. [Telegram: setWebhook e getWebhookInfo](https://core.telegram.org/bots/api#setwebhook).

**Um bot tem um webhook ativo.** Registrar um túnel local com o bot de produção direciona as próximas entregas para esse túnel. Prefira um bot separado para desenvolvimento ou restaure explicitamente a URL e, quando utilizado, o secret de produção ao terminar. [Telegram: recebimento de atualizações](https://core.telegram.org/bots/api#getting-updates).

## Configurar o Railway

### Variáveis e publicação

Na primeira ativação da versão que exige o header, siga o roteiro de ativação inicial adiante: aplique as variáveis na versão antiga, registre o secret no Telegram e só então publique a versão estrita. Os passos gerais abaixo também servem para atualizações posteriores.

1. Abra o projeto no Railway e selecione o ambiente e o serviço da **API**.
2. Em **Variables**, cadastre ou confira as chaves abaixo. Os dois sublinhados representam a hierarquia de configuração do .NET.
3. Revise as alterações pendentes e a versão que será publicada; aplique o deployment para que as variáveis alteradas tenham efeito. [Railway: variáveis](https://docs.railway.com/variables).
4. Confira os logs de inicialização e acesse `https://<DOMINIO_PUBLICO>/health`.
5. Registre o domínio público no Telegram pelo procedimento acima e teste `/start` de um chat autorizado.

| Variável no serviço da API | Uso |
|---|---|
| `Telegram__BotToken` | Token obtido com o BotFather, sem o prefixo `bot` |
| `Telegram__AllowedChatIds__0` | Primeiro chat autorizado |
| `Telegram__AllowedChatIds__1` | Segundo chat, se necessário; continue os índices para outros |
| `ConnectionStrings__DefaultConnection` | Conexão PostgreSQL compatível com Npgsql |
| `Telegram__WebhookSecret` | Secret obrigatório; deve corresponder ao `secret_token` registrado no Telegram |
| `Ai__ApiKey` | Chave Gemini para `/ai` e extração de notas por foto; guardar como secret, nunca no repositório |

Preserve a conexão existente se ela já funciona. Um exemplo de formato Npgsql é `Host=<HOST>;Port=<PORTA>;Database=<BANCO>;Username=<USUARIO>;Password=<SENHA>`. Não substitua automaticamente essa configuração por uma URL de conexão de outro formato.

O Dockerfile atual faz a API escutar na porta **8080**; confira se o domínio do serviço encaminha para essa porta. O healthcheck definido em `railway.toml` usa `/health`. Não é necessário registrar o webhook novamente a cada publicação da API se a URL continuar igual.

### Ativação inicial de WebhookSecret

A API exige `Telegram:WebhookSecret` e verifica o header `X-Telegram-Bot-Api-Secret-Token` antes de executar comandos ou enviar respostas. Header ausente, incorreto ou com múltiplos valores recebe HTTP 401, sem operação financeira ou envio. Updates autenticados ignorados e chats não autorizados recebem HTTP 200 sem operação ou envio. Este roteiro é operacional e deve ser executado ao publicar a versão; não foi executado durante a implementação.

Escolha um secret próprio aleatório e guarde-o no gerenciador de segredos. A lista de chats autorizados continua independente da autenticação. O parâmetro `secret_token` aceita de 1 a 256 caracteres, usando apenas `A-Z`, `a-z`, `0-9`, `_` e `-`. [Telegram: secret_token](https://core.telegram.org/bots/api#setwebhook).

#### Gerar e guardar o secret

O WebhookSecret é criado por você; não é um novo token fornecido pelo BotFather. Em uma sessão PowerShell privada, gere 32 bytes aleatórios e converta-os em 64 caracteres hexadecimais, compatíveis com o Telegram:

```powershell
$webhookSecretBytes = New-Object byte[] 32
$webhookSecretGenerator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $webhookSecretGenerator.GetBytes($webhookSecretBytes)
    $webhookSecret = -join ($webhookSecretBytes | ForEach-Object { $_.ToString('x2') })
}
finally {
    $webhookSecretGenerator.Dispose()
}
Set-Clipboard -Value $webhookSecret
```

O comando copia o valor para a área de transferência sem imprimi-lo. Guarde-o no gerenciador de segredos e cole-o na variável `Telegram__WebhookSecret` do serviço da API no Railway. No registro PowerShell do webhook, informe esse mesmo valor na entrada protegida para enviá-lo como `secret_token`. Não gere outro valor entre essas duas etapas. Não compartilhe nem sincronize a área de transferência enquanto ela contiver o secret.

Para usar esse valor também nos User Secrets locais, na mesma sessão:

```powershell
dotnet user-secrets set "Telegram:WebhookSecret" $webhookSecret --project src/FinanceBot.Api
```

Prefira um secret diferente para cada bot/ambiente. Ao terminar de guardar e cadastrar o valor, limpe a área de transferência e as variáveis da sessão:

```powershell
Set-Clipboard -Value ''
Remove-Variable webhookSecret, webhookSecretBytes, webhookSecretGenerator -ErrorAction SilentlyContinue
```

Gerar e guardar o valor não ativa a autenticação; a publicação e o registro precisam seguir a ordem abaixo.

#### Publicar a versão com autenticação

Para evitar que a API passe a exigir o header antes de o Telegram enviá-lo:

1. Confirme a URL HTTPS de produção, o ambiente, o serviço da API e a versão em execução.
2. Cadastre `Telegram__WebhookSecret` e confira token e chats permitidos. Aplique as variáveis **ainda na versão que não exige o header**. Antes de aplicar alterações pendentes, confira se o deployment incluirá também código novo.
3. Execute o registro PowerShell com a mesma URL de produção e o secret cadastrado. A versão antiga ignora o header adicional enviado pelo Telegram. Confirme sucesso e teste `/start`.
4. Publique a versão que exige o header, com as variáveis já aplicadas. Acompanhe os logs de inicialização.
5. Consulte `getWebhookInfo`, compare eventuais erros com o horário da publicação e teste `/start` novamente.
6. Confira que uma chamada direta ao webhook sem o secret recebe HTTP 401, sem executar comando nem enviar resposta. Esse comportamento também está coberto por testes automatizados.

Se a versão que exige o header já estiver publicada, confira e aplique as opções necessárias e registre no Telegram o mesmo secret para restabelecer as entregas. Preserve a fila de atualizações; somente /ai reconhece reentregas temporariamente em memória; os comandos financeiros antigos continuam sem essa proteção.

Para desenvolvimento local, acrescente `Telegram:WebhookSecret` aos User Secrets da API e registre o túnel com esse valor. Exemplo com marcador:

```powershell
dotnet user-secrets set "Telegram:WebhookSecret" "<WEBHOOK_SECRET>" --project src/FinanceBot.Api
```

Substitua o marcador apenas na máquina local; não salve credenciais reais no guia, em scripts versionados ou em histórico compartilhado.

### Consultar logs

Em `Production`, `appsettings.Production.json` configura `Microsoft.EntityFrameworkCore.Database.Command` em `Warning`: consultas SQL executadas com sucesso deixam de gerar logs informativos, mas avisos e erros dessa categoria continuam sendo registrados. Os logs de webhook e inicialização do banco permanecem em `Information`. Em desenvolvimento, o nível padrão continua exibindo as consultas. Variáveis de ambiente podem sobrescrever esse filtro, por exemplo `Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command`; não é necessário cadastrar essa variável no Railway para aplicar o padrão versionado.

No Railway, abra o serviço da **API**, selecione o deployment e consulte os logs de execução. **Build Logs** mostram a compilação; os logs do serviço **PostgreSQL** mostram o banco. Para pesquisar serviços e períodos, use **Observability / Log Explorer**. O Railway captura a saída padrão e a saída de erro dos serviços. [Railway: logs](https://docs.railway.com/observability/logs).

Os logs usam `ILogger` e a saída de console padrão. `TelegramWebhookCompleted` registra o identificador HTTP existente (`RequestId`), duração monotônica em milissegundos (`DurationMs`), etapa (`Stage`), resultado (`Outcome`) e comando reconhecido (`Command`), quando aplicável. Os resultados são `ignored` para update sem conteúdo/chat válido ou chat não autorizado, `rejected` para autenticação recusada, `processed` para execução síncrona concluída, `accepted` para /ai aceito em memória e `failed` para falha inesperada de execução. O comando é limitado aos oito nomes implementados; texto, argumentos e comandos desconhecidos não são registrados. `processed` não comprova entrega: o sender pode registrar um erro HTTP e retornar normalmente, ou lançar uma falha de transporte capturada pelo endpoint, mantendo HTTP 200 depois da operação.

Os nomes acima identificam eventos estruturados; o console padrão pode mostrar apenas o número do evento. Para localizar o processamento no Railway, busque a categoria `TelegramWebhook` com `[1001]` ou o texto `Telegram webhook processing completed`. Para o banco, busque `[1100]`, `[1101]`, `[1102]` e `[1103]`. O evento de retry contém o texto `Database temporarily unavailable`.

O startup registra `DatabaseInitializationStarted`, seguido de `DatabaseInitializationCompleted` ou `DatabaseInitializationFailed`. `Stage` identifica `resolve`, `inspect` ou `migrate`; a conclusão informa `completed` para provedor relacional e `skipped` para não relacional. A falha informa somente tipo de exceção e SQLSTATE PostgreSQL quando disponível, além da duração, sem connection string ou mensagem bruta. A validação das opções ocorre antes dessa etapa. Em PostgreSQL, `MigrateAsync` verifica e aplica apenas migrations pendentes.

Para `57P03` durante migrations, as três primeiras falhas registram `DatabaseInitializationRetrying` (`1103`) em Information, com tentativa, máximo de quatro tentativas e espera em segundos. Cada nova tentativa usa outro contexto; as esperas são canceláveis. Recuperação dentro desse limite termina com `1101`, sem o evento de falha `1102`. A quarta falha, ou qualquer outro erro, gera `1102` e é propagada; nesse caso o runtime ainda pode imprimir a exceção não tratada. A duração final inclui as esperas. Mensagens de inicialização, recuperação e conexões recusadas emitidas pelo próprio PostgreSQL podem continuar aparecendo.

O HttpClient do Telegram tem os loggers automáticos removidos, inclusive em Trace, pois a URI contém o token. Falhas de envio registram etapa, tipo de exceção e status quando disponível, sem URI, mensagem de exceção, corpo bruto, secret ou texto financeiro. Não habilite logs sensíveis do EF. Uma falha de envio após concluir o comando mantém HTTP 200; consulte os dados antes de reenviar comandos financeiros.

Para fotos, procure `TelegramWebhook[1300]` / `InvoiceProcessingCompleted`. O evento contém `RequestId`, duração monotônica, `Stage`, `Registration` (`Confirmed`, `PartiallyConfirmed`, `NotSaved` ou `Unknown`) e `Delivery` (`http_accepted` ou `failed`). `http_accepted` significa somente retorno HTTP bem-sucedido de todas as partes, sem comprovar que o usuário as recebeu/leu. `AcceptedParts` e `PlannedParts` permitem reconhecer envio interrompido. O endpoint para na primeira falha e mantém HTTP 200 após resultados tratados, sem repetir o lote ou o envio.

O mesmo evento inclui `Model` (somente um identificador do catálogo conhecido) e `FailureDetail`, uma descrição operacional fixa da aplicação. HTTP 503 do Gemini produz `Reason=provider_unavailable` e orientação de aguardar ou escolher outro modelo manualmente com `/model`. Esse status indica possível sobrecarga/indisponibilidade do serviço; sozinho não identifica a causa exata nem comprova incompatibilidade da imagem/modelo. Erros HTTP 400, 404, 500 e 504, cota, permissões, transporte, protocolo e persistência também recebem detalhes seguros por etapa. Não se lê nem registra o corpo de erro para compor esse diagnóstico.

`CancellationSource` diferencia `RequestAborted`, `PreparationTimeout`, `PersistenceTimeout`, `ApplicationStopping` e `DependencyCancellation` quando há sinal suficiente. `RequestAborted`, `PreparationExpired`, `PersistenceExpired` e `ApplicationStopping` preservam os sinais observados; mais de um pode estar ativo. Uma requisição abortada não identifica por si só qual cliente/proxy a interrompeu. `DeliveryCancellationSource` e `DeliveryExpired` ficam separados e identificam também `DeliveryTimeout`. Falha ou cancelamento de entrega nunca altera `Registration` nem substitui o motivo/status primário.

`SelectionMs`, `GetFileMs`, `DownloadMs`, `ExtractionMs`, `ValidationMs`, `PersistenceMs`, `FinancialEvaluationMs` e `DeliveryMs` medem cada etapa com relógio monotônico, inclusive a espera interrompida. Os prazos de preparação e persistência são encerrados ao terminar suas etapas: uma consulta financeira posterior não é classificada como timeout de uma gravação já concluída. Categoria inválida e cancelamentos esperados ficam em Warning quando o relatório é aceito sem falha acessória; falhas do provedor ou da entrega permanecem Error.

`FailureStage`, `Reason`, `ExceptionType` e `StatusCode` preservam a falha primária. `DeliveryExceptionType`/`DeliveryStatusCode` ficam separados, assim como `FinancialExceptionType` e `FormattingExceptionType`: falhar ao enviar o aviso de cota não sobrescreve o HTTP 429 original. Os motivos são controlados, como `quota_exceeded`, `provider_authentication`, `blocked_content`, `empty_content`, `missing_api_key`, `transport_error`, `invalid_json`, `size_limit`, `preparation_timeout`, `cancelled`, `operation_timeout`, `not_saved` e `commit_unknown`. Não se registra imagem, corpo, nome de produto, valor financeiro, chave, URL com token ou mensagem/objeto de exceção. Registro confirmado com erro de entrega continua confirmado; ausência de resposta pede `/listar`, sem promessa de aviso posterior.

Para `/ai`, `accepted` registra somente a aceitação no webhook. No serviço da **API**, procure `FinanceBot.Api.Ai.AiWorker[1200]` ou `AI query processing completed`. O evento `AiQueryCompleted` registra duração desde a aceitação, resultado (`processed`, `failed`, `cancelled` ou `expired`), etapa final (`Stage`), etapa da falha original (`FailureStage`), motivo (`FailureReason`), orientação segura (`FailureDetail`), tipo de exceção e status HTTP quando disponível. Sucesso é Information, falha é Error e cancelamento/expiração é Warning. As etapas da execução são `resolve`, `provider`, `financialTool`, `finalAnswer` e `sendMessage`; expiração na fila usa `queue`. Enviar o aviso muda `Stage` para `failureNotice`, preservando `FailureStage` e a causa original. Se esse envio lançar outra exceção, ela fica separada em `NoticeExceptionType` e `NoticeStatusCode`.

Exemplo de diagnóstico sem chave: `reason: missing_api_key; detail: Gemini API key is not configured. Configure Ai:ApiKey (environment variable Ai__ApiKey).` Configure a variável no serviço da API e aplique as alterações no Railway. Trocar `/model` não corrige ausência de chave.

Os avisos de `/ai` no próprio Telegram distinguem os erros conhecidos do provedor e sugerem troca manual por `/model`. Para HTTP 503, explicam indisponibilidade temporária do Google/Gemini; para HTTP 429, limite/cota; para 401/403, chave/permissões; para 404, modelo/endpoint; para 400/500/504, solicitação recusada, erro interno ou timeout. Chave ausente tem orientação de configuração local, e causas desconhecidas mantêm o aviso genérico. A troca não é automática e não cria nova chamada ao provedor. Todos os avisos continuam sujeitos ao prazo original e à regra de não iniciar outro envio quando o envio falha.

| `FailureReason` | Diagnóstico |
|---|---|
| `missing_api_key` | `Ai:ApiKey` / `Ai__ApiKey` ausente ou em branco; não houve chamada Gemini |
| `provider_http_error` | Falha HTTP ou transporte Gemini; `StatusCode` distingue respostas como 400, 403, 404, 429 e 503. Sem resposta HTTP, o status fica nulo |
| `invalid_provider_response` / `invalid_json` | Resposta fora do protocolo, orçamento de payload excedido ou JSON inválido |
| `invalid_tool_arguments` | Parâmetros de ferramenta rejeitados; a resposta orienta reformular períodos e filtros |
| `tool_unavailable` | Ferramenta ou operação indisponível; resposta operacional descreve capacidades e exemplos aceitos |
| `invalid_final_answer` | Resposta final vazia ou com comprimento incompatível |
| `deadline_exceeded` / `application_stopping` / `operation_cancelled` | Prazo total esgotado, encerramento da API ou cancelamento de operação |
| `database_error` | Exceção do provedor de banco durante uma operação |
| `telegram_http_error` / `http_error` | Falha HTTP/transporte no envio ou em outra operação externa |
| `unexpected_error` | Falha não classificada; use a etapa e o tipo de exceção para investigar |

As descrições de diagnóstico são fixas e controladas pela aplicação: o log não inclui mensagens/objetos de exceção, perguntas, dados financeiros, respostas, credenciais ou corpos Gemini. Um status HTTP indica a classe da falha, sem expor o corpo do provedor ou garantir seu motivo específico. `processed` não comprova entrega ao Telegram; falhas HTTP que o sender registra sem lançar continuam nos logs do próprio sender. O cliente Gemini remove loggers HTTP automáticos inclusive em Trace; não habilite logs de corpos ou credenciais em componentes externos.

Rejeições de ferramentas também informam `ToolName` (somente catálogo conhecido, ou `unsupported`), `ValidationCode` e `ValidationField` quando identificados. Exemplos: `UnsupportedPeriod` com campo `kind`, `InvalidField` com campo `offset`, ou `MissingComparisonPeriod` com campo `previous_period`. Esses códigos distinguem erros sem registrar nomes arbitrários, valores dos argumentos ou datas financeiras. Campos fora da lista controlada aparecem sem nome. O evento antigo com apenas `invalid_tool_arguments` não permite determinar retrospectivamente qual argumento foi rejeitado. A resposta operacional diferencia ferramenta indisponível de parâmetros inválidos, sem nova chamada ao modelo.

Mensagens de inicialização do PostgreSQL, isoladamente, não identificam a causa do reinício. Correlacione os horários com os deployments e eventos do serviço antes de atribuí-las a cold start. A mensagem de que o diretório já contém um banco indica reutilização dos dados existentes.

## Diagnóstico

- **`sendMessage` responde 404:** confira se o token está correto e foi salvo sem o prefixo `bot`.
- **Webhook retorna 502 ou 503:** confirme que a API está rodando na porta 5000, que o túnel aponta para essa porta e que a URL registrada ainda está atual.
- **O bot ignora mensagens:** confira se o chat de origem está incluído em `Telegram:AllowedChatIds` e se o perfil está em `Development`.
- **Telegram entrega a mesma atualização novamente:** confira `getWebhookInfo` e os logs. O Telegram pode tentar novamente quando não recebe uma confirmação de sucesso a tempo; falhas de roteamento ou persistência também devem ser investigadas.
- **API não inicia no Railway:** confira as chaves indicadas pela validação, as variáveis no serviço e ambiente corretos, se o deployment das alterações foi aplicado e os logs de conexão/migrations.
- **HTTP 401 no webhook:** confira se a versão ativa da API e o registro no Telegram usam o mesmo secret e se há um único valor no header. A lista de chats permitidos continua sendo uma verificação separada.
- **Despesa registrada, mas sem resposta:** confira falhas de `sendMessage` nos logs da API; consulte `/listar` antes de repetir `/compra`, para evitar duplicação.
- **PostgreSQL responde `57P03`:** confira `1103` para as tentativas e `1101` para recuperação bem-sucedida, correlacionando com `ready to accept connections` no banco. Se houver `1102` após quatro tentativas, o banco não ficou disponível dentro do limite; confira os eventos e o estado do serviço PostgreSQL no Railway. O retry da API não impede reinícios do banco.

Ao compartilhar diagnóstico, remova tokens, secrets, strings de conexão e dados pessoais. Exceções de chamadas ao Telegram podem conter o token na URL.
