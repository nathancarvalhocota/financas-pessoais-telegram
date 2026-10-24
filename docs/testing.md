# Testes

Execute os testes pela raiz do repositório:

```powershell
dotnet test FinanceBot.sln
```

Para executar apenas um dos projetos:

```powershell
dotnet test tests/FinanceBot.UnitTests/FinanceBot.UnitTests.csproj
dotnet test tests/FinanceBot.IntegrationTests/FinanceBot.IntegrationTests.csproj
```

Para compilar sem executar os testes:

```powershell
dotnet build FinanceBot.sln
```

## Projetos e escopo atual

- **FinanceBot.UnitTests:** cobre regras de categoria, ciclos, limites e limiares de alerta; também testa o roteamento de comandos, registro e exclusão em repositórios em memória, composição de Infrastructure e envio HTTP ao Telegram.
- **FinanceBot.IntegrationTests:** usa `WebApplicationFactory<Program>` para enviar updates ao endpoint real da aplicação. Os testes verificam respostas, autorização de chats, persistência de comandos e mensagens de saída capturadas por um `HttpMessageHandler` de teste.

Os testes de comandos ficam em `FinanceBot.UnitTests/Api/Commands` e instanciam o router e seus handlers com repositórios em memória, sem iniciar um servidor HTTP. Os testes de domínio continuam em `FinanceBot.UnitTests/Domain`.

Os testes de `/compra` cobrem o parser puro e seus erros tipados, vírgula/ponto, menção ao bot, normalização de categoria, precedência das falhas e valor não finito por overflow. `ExpenseTests` verifica criação válida/inválida, ausência de setters/construtores públicos e ausência de nova regra de tamanho de descrição. Os testes do handler verificam dados de `RegisterExpenseResult`, UTC, ausência de limite/histórico, igualdade/ultrapassagem, maior limiar cruzado e não repetição, além dos três estados de comparação por categoria. Um cenário focado comprova persistência antes das consultas, propagação do CancellationToken e uma única leitura atual compartilhada por limite e alerta, seguida de uma leitura anterior. Falhas de persistência e de cada consulta são propagadas, preservando a compra quando já gravada.

O formatter de compra tem comparações exatas de confirmação, erros, progresso e uma mensagem completa de alerta, incluindo ordem das categorias, percentuais e diferenças. O webhook cobre compra sem limite, limite igual/ultrapassado, os três limiares de alerta e precedência de falhas sem gravação. `/info` e `/setcommands` incluem `/model` e preservam os comandos anteriores.

Uma entrada malformada de `/compra` com uma sequência longa de espaços exercita backtracking e o timeout do parser, retornando erro de sintaxe sem acessar repositórios. Os valores esperados de datas nos testes de parsing, listagem e fronteiras do router usam cultura invariável para não depender da cultura do ambiente de execução.

Os testes de `/deletar` verificam `DeleteExpenseResult.Success` com todos os campos de `ExpenseItem`, `NotFound` com o ID solicitado e erros específicos de sintaxe e ID. Cobrem zeros iniciais, maiúsculas/espaços, ID máximo, zero, overflow, negativos, menção ao bot e precedência da sintaxe sobre o valor. Entradas inválidas não acessam o repositório; ausência não exclui, e sucesso exclui apenas a compra buscada. Verificam também ordem de busca/exclusão, propagação de `CancellationToken` e exceções de ambas as operações, inclusive cancelamento. Comparações exatas de texto ficam no formatter e em cenários do webhook com Telegram simulado. O fluxo HTTP confirma exclusão efetiva, preservação de outra compra, repetição como não encontrado e erros sem alterar os campos persistidos.

Os testes de `/listar` separam parser, handler e formatter. O parser verifica datas inclusivas, seleção por ciclo ou intervalo, limites UTC com fim exclusivo, formatos vigentes, normalização, ordem e duplicatas dos filtros e erros tipados com precedência preservada. O handler verifica `ListExpensesResult.Success`, itens e total após inclusão/exclusão, lista vazia como sucesso, uma única consulta com limites/token exatos e ausência de IO em falhas de entrada. Também verifica propagação de falhas inesperadas e cancelamento da consulta. O formatter compara mensagens completas, cabeçalhos de ciclo/intervalo, duplicatas, todas as variantes de lista vazia e erros; um teste confirma que apresenta itens e total já preparados. O webhook com Telegram simulado verifica mensagens exatas, fronteiras inclusiva/exclusiva, ordem decrescente, filtros e totais, data da mensagem na virada do ciclo, ausência de alterações persistidas e exibição dos instantes em UTC. Os testes legados de texto do router foram mantidos.

Os testes de `/limite` verificam as variantes e erros de `CategoryLimitResult`, consulta sem limite, definição/atualização, remoção com zero inclusive sem registro existente e precedência entre sintaxe, categoria e valor. A entidade é testada contra criação/alteração inválidas, preservação de estado e progresso com arredondamento e igualdade ao limite. As comparações de mensagens ficam no formatter, nos testes legados do router e em cenários selecionados do webhook; o fluxo HTTP cobre consulta, definição, atualização, progresso, valor inválido e remoção.

`CategoryLimitRepositoryTests` verifica inserção, materialização em contextos distintos, atualização preservando ID/categoria e exclusão com EF InMemory. Um registro legado com categoria inválida verifica que a materialização preserva os dados e que a alteração controlada recusa o estado inválido. Um teste de metadados com Npgsql, sem conexão ao banco, confere tabela, colunas, chave gerada, categoria textual, índice único e `double precision`. Isso verifica a configuração do modelo, sem executar PostgreSQL ou migrations.

`ExpenseRepositoryTests` também verifica inserção/materialização em contextos distintos com todos os campos e ID preservados, exclusão e leitura de dados legados inválidos sem transformação. Metadados Npgsql, sem conexão, conferem o schema existente da compra, inclusive categoria textual, `double precision`, instante e tamanhos de colunas. A nova migration de configuração não altera esse schema financeiro.

Os testes de períodos verificam as consultas observáveis dos comandos: início UTC inclusivo, fim UTC exclusivo, último dia completo, viradas de mês/ano e ano bissexto. Um intervalo explícito em fevereiro de 2019 cobre um dia de 25 horas em São Paulo e verifica que o fim é calculado no calendário local antes da conversão. Também cobrem a escolha do ciclo pela data da mensagem em `/compra` e `/listar`, por `TimeProvider` em `/limite`, os totais de limite/alerta, as datas inclusivas das respostas, a ordenação decrescente e a exibição vigente dos instantes. `ExpenseRepositoryTests` exercita o filtro e a ordenação da implementação real com EF InMemory nas fronteiras do intervalo.

`PersistenceCompatibilityTests` compara o modelo relacional atual com o alvo de `AddGlobalModelSelection` e com o snapshot, exigindo ausência de diferenças. Comparado ao alvo anterior, `AddLimiteCategoria`, admite somente a criação de `model_selection`, com suas colunas e restrição de chave global, e a inserção da seleção padrão. Também gera o SQL de aplicação e reversão da nova migration sem conexão e verifica que compras e limites não são afetados. As duas entidades financeiras continuam lendo e escrevendo os mesmos onze nomes de categoria em português. Essas verificações usam os metadados, conversores e gerador SQL do Npgsql sem conectar ao PostgreSQL.

Os testes de `/model` verificam consulta, cada opção do catálogo, sintaxe/modelo inválido sem IO, propagação de cancelamento e confirmação somente após a gravação. Falha de persistência não confirma a troca. O webhook com Telegram simulado cobre respostas, compartilhamento entre chats autorizados, seleção preservada ao recriar o host, ausência de acesso à configuração em falhas de autenticação/autorização, ajuda e logs sem argumentos ou mensagens de exceção. A recriação compartilha apenas o armazenamento EF InMemory por uma raiz explícita; isso não comprova persistência relacional ou após reinício real do processo. `ModelSelectionRepositoryTests` verifica padrão, trocas sucessivas numa única linha e rejeição de escolha inválida em contextos distintos. Nenhum desses testes chama Gemini.

## Limites dos testes de integração

Os testes de `/ai` usam integração Gemini roteirizada e HTTP simulado. Cobrem períodos, referência fixa, cortes UTC/local, ano omitido, anos bissextos, sete dias completos e transições históricas de São Paulo, incluindo meia-noite inexistente em 04/11/2018. Validam campos/tipos/enumerações/filtros antes de consultar, dados vazios/zero/inválidos, arredondamento, 30 consultas sucessivas sem teto artificial, contexto independente e resposta longa recusada sem nova geração. O contrato HTTP verifica múltiplas chamadas por turno, conteúdo integral com assinaturas/IDs, schema, instruções, erros, limites de payload e ausência de loggers sensíveis em Trace.

O webhook simulado verifica confirmação enquanto Gemini aguarda, autorização antes da seleção de modelo, modelo capturado apesar de `/model` concorrente, consulta após término da requisição, reentregas por update e pergunta idêntica em update novo, perda de contexto/deduplicação ao recriar host, falhas seguras sem retry ou relatório alternativo, fila e deadline único, cancelamento de resposta e aviso no envio, nenhum envio tardio mesmo com provedor ignorando cancelamento e preservação dos comandos síncronos. Os relógios e dependências são controlados; não há Gemini ou Telegram reais.

`FinancialAnalyticsTests` verifica categorias com empates, participações sobre somas brutas antes de arredondar centavos, médias diária/por despesa/por dia com registros, denominadores, estados sem base e legados não finitos. Cobre dias sem registros, hoje parcial, exclusão do futuro, períodos passados, fevereiro bissexto, dias históricos de 25 horas e início real de todo o histórico, inclusive vazio. Séries expõem ordem cronológica, limites locais e cobertura parcial. O contrato Gemini verifica parâmetros de agrupamento/média e instruções para explicar as definições sem cálculos pelo modelo. Um fluxo de `/ai` com Gemini roteirizado usa categorias e série semanal com média diária no mesmo turno, aprofunda por média de Mercado em outro turno e entrega uma única resposta, preservando despesas e privacidade dos logs.

`ExpenseSummaryRepositoryTests` usa EF InMemory para testar agregação sobre mais de mil despesas, histórico antigo, filtros, limites e dados legados sem tracking ou escrita. Verifica grupos por categoria/dia/semana/mês, offsets de verão -02 e inverno -03, datas locais distintas e repetição de hora na transição histórica. `ToQueryString` sobre as consultas reais com Npgsql verifica tradução de `SUM`, `COUNT`, `MIN`, datas distintas, contagem de inválidos, filtros UTC e agrupamentos por categoria/dia/semana/mês com `AT TIME ZONE 'America/Sao_Paulo'`, sem abrir conexão. Isso comprova geração de SQL, não execução no PostgreSQL. A validação relacional real e a avaliação dos modelos na conta ficam pendentes de ambiente autorizado; não usar banco pessoal, conexão real ou Docker nesta execução.

Os testes de integração substituem o `FinanceBotDbContext` de produção pelo provedor EF Core InMemory. Eles não exercitam PostgreSQL, Npgsql ou migrations. Embora o projeto declare o pacote `Testcontainers.PostgreSql`, os testes atuais não criam um banco PostgreSQL com Testcontainers.

As chamadas de saída ao Telegram são simuladas; os testes não precisam de token real, rede externa nem chat do bot.

Os testes de logs capturam eventos estruturados e verificam resultado, etapa, duração não negativa e correlação com o `TraceIdentifier` já presente na requisição. Cobrem os oito comandos reconhecidos, tokens desconhecidos com marcadores privados, updates ignorados, autenticação recusada, execução com falha e conclusão com erro HTTP/transporte no envio. O resultado `processed` não é uma confirmação de entrega ao Telegram. Marcadores fictícios de credenciais, descrição, valor, corpo e mensagem de exceção não podem aparecer nos logs capturados em Trace.

`DatabaseInitializationTests` cobre início e conclusão com EF InMemory (`skipped`), falhas nas etapas de resolução/inspeção e os caminhos relacional normal e com falha. Para os caminhos relacionais, substitui `IMigrator` do EF por uma implementação de teste, sem conexão real. Verifica chamada única em sucesso imediato ou erros diferentes de `57P03`, recuperação após uma a três falhas transitórias, limite de quatro tentativas, erro permanente após uma falha transitória, contextos novos e descartados entre tentativas, CancellationToken e cancelamento durante a espera ou antes do startup. Um `TimeProvider` controlado permite conferir as esperas de 2, 4 e 8 segundos sem esperar tempo real. Os testes verificam também os logs de retry em Information, uma única falha final, etapa, duração, tipo e SQLSTATE, mantendo connection string e mensagem bruta fora dos logs. Esses testes verificam a coordenação do startup, não executam migrations ou validam PostgreSQL.

As fixtures fornecem token, secret e chats explicitamente, sem depender de credenciais locais. Os testes HTTP cobrem header correto, ausente, incorreto, múltiplo e agregado; recusa não persiste nem envia. Cobrem também updates autenticados ignorados, chat não autorizado, HTTP 200 após falha de envio de uma compra já gravada e propagação de exceção na execução do comando.

Os testes de opções exercitam caracteres e comprimentos do secret, token vazio, secret igual ao token e lista vazia. Os testes de startup verificam que opções inválidas falham antes de resolver o DbContext. Testes de logs usam o registro de HttpClient de produção em Trace e credenciais, mensagem, corpo HTTP e exceções fictícios identificáveis, cobrindo sucesso, erro HTTP e transporte; o endpoint também é verificado com mensagem e exceção interna contendo dados sensíveis. Os testes não habilitam logs sensíveis do EF.
