# Arquitetura

O FinanceBot recebe comandos do Telegram por um webhook, executa os fluxos de aplicação e persiste as compras e os limites no PostgreSQL.

## Projetos e dependências

- **FinanceBot.Api:** inicializa a aplicação e compõe as dependências. Organiza o webhook em `Endpoints`, o envio HTTP ao Telegram em `Messaging`, as opções em `Configuration` e o router, handlers, parsing e formatação em `Commands`.
- **FinanceBot.Domain:** contém compras, categorias, limites, regras de ciclo e alerta e contratos de persistência. `IExpenseRepository` fica em `Expenses` e `ICategoryLimitRepository` em `CategoryLimits`, junto das entidades correspondentes. `Models` contém o catálogo controlado, a seleção global e `IModelSelectionRepository`.
- **FinanceBot.Infrastructure:** implementa os contratos de persistência com EF Core e PostgreSQL, configura o `DbContext` e contém as migrations.

A API referencia Domain e Infrastructure. Infrastructure referencia apenas Domain entre os projetos da solução. Domain não depende dos outros projetos nem de ASP.NET Core, EF Core ou Telegram.

## Fluxo de uma mensagem

1. `TelegramWebhookEndpoint` exige um único header `X-Telegram-Bot-Api-Secret-Token` igual a `Telegram:WebhookSecret`. Ausência, valor incorreto ou múltiplos valores retornam HTTP 401 sem execução ou envio. Depois, ignora mensagens sem texto válido e verifica se o chat está em `Telegram:AllowedChatIds`; updates autenticados ignorados e chats não autorizados recebem HTTP 200.
2. `TelegramCommandRouter` identifica o comando e delega ao handler correspondente.
3. O handler consulta ou altera os dados pelo contrato do repositório em Domain.
4. A implementação do repositório em Infrastructure consulta ou grava no PostgreSQL.
5. A API envia a resposta ao Telegram pelo `TelegramMessageSender`.

`/start` e `/info` respondem sem consultar o banco. A lista de comandos e seus formatos fica em [`commands.md`](commands.md).

As expressões regulares de parsing dos comandos financeiros têm timeout de um segundo por execução. Parsers e handlers convertem `RegexMatchTimeoutException` em seus erros tipados de sintaxe antes de qualquer acesso ao repositório; o formatter mantém a orientação de uso existente. Esse tratamento fica restrito ao parsing e não captura falhas de persistência ou consulta.

O router mantém um `switch` para selecionar os quatro handlers financeiros e as respostas estáticas, com saída `Task<string>`. Os handlers recebem texto e contratos de repositório e podem ser instanciados sem servidor HTTP, `HttpContext`, sender ou `DbContext`. Todos os quatro retornam resultados estruturados apresentados por formatters. O handler de `/limite` retorna `CategoryLimitResult`, com variantes `Queried`, `Updated`, `Removed` e `Failure` e erros específicos; o router chama `CategoryLimitFormatter` para apresentar o resultado. Consulta sem limite é um resultado normal com progresso ausente. O handler de `/compra` retorna `RegisterExpenseResult`, apresentado por `RegisterExpenseFormatter`. `/deletar` retorna `DeleteExpenseResult`, apresentado por `DeleteExpenseFormatter`. `/listar` retorna `ListExpensesResult`, apresentado por `ExpenseListFormatter`. `/start`, `/info` e comando desconhecido permanecem mensagens estáticas.

`CategoryLimitCommandHandler` coordena consulta, remoção e upsert e traduz erros de criação do domínio para erros de comando. O formatter só apresenta dados e erros, sem acessar repositórios ou calcular regras financeiras. `CategoryLimit.EvaluateProgress` recebe o total já consultado pelo handler e devolve os dados do progresso.

O router também delega `/model` a `ModelSelectionCommandHandler`, que valida a sintaxe e o catálogo antes de acessar `IModelSelectionRepository`. O resultado tipado distingue consulta, alteração e entrada inválida; `ModelSelectionFormatter` apresenta seleção, confirmação ou uso com catálogo. A confirmação exige gravação concluída. Exceções de persistência e cancelamento são propagadas, sem confirmação falsa. O comando não usa integração Gemini. A autenticação por secret e a autorização do chat continuam no endpoint, antes de executar qualquer consulta ou gravação da seleção.

`RegisterExpenseCommandHandler` chama o parser puro `ExpenseParser`, traduz falhas tipadas de parsing e criação de `Expense` para erros específicos e persiste antes de consultar limite e gastos. Uma única leitura do ciclo atual alimenta progresso e alerta; o ciclo anterior completo tem uma consulta separada. O sucesso contém `ExpenseItem`, progresso opcional e `SpendingPaceAlert` opcional. O handler prepara percentuais, diferenças e os estados de comparação por categoria (`NoSpending`, `NoHistory` e `Comparable`); o formatter apresenta esses dados, mantendo confirmação, limite e alerta nessa ordem. Exceções inesperadas de persistência ou consulta continuam sendo propagadas.

`DeleteExpenseCommandHandler` mantém entrada textual e `CancellationToken`, valida sintaxe e ID antes de acessar o repositório e coordena busca e exclusão. `DeleteExpenseResult.Success` contém `ExpenseItem` da compra removida, `NotFound` contém o ID solicitado e `Failure` distingue `InvalidSyntax` de `InvalidId`. O repositório continua responsável por persistir a exclusão. O formatter apenas apresenta o resultado; falhas inesperadas de busca/exclusão e cancelamento são propagadas, sem virar ausência ou confirmação.

`ExpenseListQueryParser` retorna consulta ou falha tipada de `/listar`, sem mensagens prontas. A consulta contém limites UTC com fim exclusivo, `ExpensePeriod` com datas inclusivas e seleção `BillingCycle` ou `DateRange`, e `CategoryFilter` com modo e categorias na ordem informada, inclusive duplicatas. O handler valida sintaxe antes do parser, consulta uma vez, aplica inclusão/exclusão, prepara `ExpenseItem` na ordem recebida do repositório e soma o total. `ListExpensesResult.Success` contém período, filtro, itens e total; lista vazia é sucesso com total zero. `Failure` carrega erro específico e não consulta o repositório. Exceções inesperadas e cancelamento da consulta continuam sendo propagados. O formatter apresenta os dados finais, sem filtrar, somar ou consultar; usa `CategoryCommandMessages` para categoria inválida, como os outros comandos.

## Composição e integrações

### Consultas em linguagem natural

Após autenticar o secret e autorizar o chat, o webhook trata `/ai` com pergunta pelo `AiWorkQueue`. Propaga `update_id`, captura a data original (fallback pelo `TimeProvider`) e consulta o modelo global antes de aceitar a tentativa. A reserva temporária de update é atômica antes da leitura do modelo, impedindo duas reentregas concorrentes de iniciarem a mesma tentativa enquanto reconhecíveis. A fila e a deduplicação são limitadas; esta também expira. A confirmação HTTP indica `accepted`, sem esperar análise ou enviar confirmação ao chat. Os demais comandos continuam síncronos pelo router; `/ai` sem pergunta usa sua orientação estática.

`AiWorker`, gerenciado pelo host, consome a fila com escopo próprio. Só retém dados imutáveis da tentativa, sem contexto HTTP ou EF da requisição. Um prazo monotônico configurável começa na aceitação e inclui espera, consultas, geração e envio. O worker usa um único token de deadline, ligado ao encerramento do host, e confere o saldo antes de iniciar resposta ou aviso. Cancelamento descarta resultados tardios mesmo quando uma dependência simulada ignora seu token. Falha no envio não inicia um segundo envio. O sender e os prazos dos comandos anteriores são preservados. Reinício perde tentativas e deduplicação; não há armazenamento ou retomada de trabalhos.

`AiQueryCoordinator` coordena uma pergunta independente por execução através de `IGeminiClient` e `FinancialTools`, sem depender de sender, HTTP ou EF. O contexto existe somente durante aquela tentativa. Permite múltiplas ferramentas por turno e turnos sucessivos sem teto fixo de chamadas. Somente `expense_totals` está disponível nesta fatia: schemas, nomes, campos, tipos, enumerações e datas são validados antes do repositório. Os filtros são valores tipados, nunca SQL ou nomes de coluna. A resposta final deve ter menos de 4096 caracteres; falha de protocolo, limite, consulta ou provedor encerra sem repetir inferência, fallback, truncamento ou relatório alternativo.

`IExpenseSummaryRepository` no Domain recebe filtros UTC estruturados. Infrastructure aplica filtros e executa `SUM`/`COUNT` sobre todo o conjunto no servidor, sem materializar histórico. Retorna contagem, soma e contagem de dados inválidos; a ferramenta sinaliza dados não confiáveis e soma não finita, distinguindo-os de ausência e total zero. Só envia agregados e cobertura local/UTC ao provedor. Categorias agrupadas, detalhes, médias, séries e comparações ficam fora desta fatia.

`GeminiClient` isola HTTP, autenticação por header, declarações de ferramentas, validação de protocolo e replay integral dos conteúdos do modelo, incluindo IDs e assinaturas de pensamento. Não usa SDK adicional, ferramentas do provedor, SQL ou execução de código. Os clientes não repetem chamadas e mantêm o modelo capturado. Há limite técnico de 1 MiB por requisição/resposta, com falha explícita; isso não é um limite de quantidade de ferramentas. Loggers HTTP automáticos são removidos; corpos, perguntas, resultados e credenciais não entram nos logs. `AiQueryCompleted` (`1200`) registra apenas duração, resultado, etapa e tipo seguro de falha. `processed` indica término do processamento e tentativa de envio, sem comprovar entrega ao Telegram.

`Program.cs` é o ponto de composição: registra os handlers, o router, o sender do Telegram, as opções e o registro de Infrastructure. `AddInfrastructure` configura o EF Core com Npgsql e conecta os contratos de repositório às suas implementações.

O endpoint de webhook é o adaptador de entrada do Telegram. `TelegramMessageSender` é o adaptador de saída: transforma a resposta da aplicação em uma chamada HTTP `sendMessage`.

`AddTelegramMessaging` registra e valida as opções e remove os loggers automáticos do HttpClient do Telegram, inclusive em Trace. Os logs de envio preservam etapa, tipo e status sem registrar URI com token, mensagem/objeto de exceção, secret ou corpo bruto. O sender mantém contrato `Task`: resposta HTTP não exitosa é registrada e retorna normalmente; exceção de transporte é registrada com campos seguros e capturada pelo endpoint, que confirma HTTP 200 após o comando concluído. Exceções da execução do comando permanecem fora desse tratamento e não viram sucesso silencioso.

O endpoint emite `TelegramWebhookCompleted` com `HttpContext.TraceIdentifier`, duração medida por relógio monotônico, etapa e resultado `ignored`, `rejected`, `processed`, `accepted` ou `failed`. Credencial inválida é recusada; update sem mensagem/texto/chat válido ou chat não autorizado é ignorado. O campo de comando contém apenas um dos oito nomes reconhecidos pelo router, nunca argumentos ou tokens desconhecidos. `processed` indica execução concluída, inclusive quando o envio falha; não comprova entrega da resposta. Falhas de execução registram somente o tipo de exceção e continuam sendo propagadas.

## Persistência e inicialização

`FinanceBotDbContext` mapeia `Expense` para `compras` e `CategoryLimit` para `limite_categorias`. A categoria é armazenada como texto; o valor é persistido como `double precision`. A tabela de limites tem índice único por categoria.

`ModelSelection` é mapeada para `model_selection`, com chave fixa `id = 1`, restrição de uma única linha global e coluna textual `model`. A migration `AddGlobalModelSelection` cria somente essa tabela e insere `gemini-3.8-flash` como seleção inicial. O repositório lê sem tracking e grava a seleção com `SaveChangesAsync`; não há configuração por chat, histórico de escolhas ou análises persistidas. A criação da configuração na migration evita uma disputa de inserção entre as primeiras trocas no banco migrado. O catálogo é validado pelo domínio e não é descoberto no provedor.

Os identificadores internos usam inglês. Os membros de `Category` (como `Category.Mercado`) permanecem em português, assim como os comandos e suas respostas. Os nomes físicos de tabelas, colunas e valores de categoria são preservados pelos mapeamentos; o snapshot acompanha os identificadores atuais sem alterar as migrations já aplicadas.

`Expense` e `CategoryLimit` têm construtores e setters privados; o EF materializa as propriedades encapsuladas sem transformar registros existentes. A criação de compra usa `Expense.Create`; não há alterações públicas de seus campos. O upsert de limite usa `UpdateAmount` ao atualizar um limite existente, preserva seu ID e continua chamando `SaveChanges` no repositório. Os mapeamentos financeiros e as migrations anteriores permanecem preservados; a nova migration acrescenta somente a configuração global.

Antes de resolver o DbContext ou aplicar migrations, a API valida token não vazio, secret distinto do token com 1 a 256 caracteres ASCII permitidos e lista não vazia de chats. A validação identifica chaves sem seus valores e não chama o Telegram. A configuração usa os provedores padrão, com User Secrets em Development e variáveis de ambiente em produção.

Em bancos relacionais, a API aplica migrations durante a inicialização, antes de começar a atender requisições. Para preparar conexão, secrets e execução local, consulte [`config.md`](config.md).

`InitializeDatabaseAsync` registra `DatabaseInitializationStarted`, `DatabaseInitializationCompleted` ou `DatabaseInitializationFailed`. As etapas são `resolve` (resolução do contexto), `inspect` (identificação do provedor) e `migrate`. Provedor não relacional termina com resultado `skipped`; relacional termina com `completed`. Os eventos finais incluem duração monotônica; falha inclui tipo de exceção e SQLSTATE quando a exceção é PostgreSQL, sem registrar objeto/mensagem de exceção ou connection string.

Somente `PostgresException` com SQLSTATE `57P03` durante `MigrateAsync` permite retry no startup: no máximo quatro tentativas, com esperas de 2, 4 e 8 segundos. Cada tentativa usa um novo escopo e contexto, descartados antes da espera. `DatabaseInitializationRetrying` (`1103`, Information) informa etapa, código, tentativa e espera, sem mensagem bruta. A duração total inclui as esperas. Outros erros falham imediatamente; esgotamento registra uma única falha final e propaga a exceção, impedindo o startup. O `CancellationToken` interrompe tentativas e esperas. As esperas usam o `TimeProvider` registrado, com fallback para `TimeProvider.System`; comandos e repositórios não recebem retry global.
