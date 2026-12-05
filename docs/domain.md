# Regras de domínio

Este documento reúne as regras financeiras compartilhadas pelos comandos. Formatos e exemplos de uso ficam em [`commands.md`](commands.md).

## Compra e categoria

Uma compra (`Expense`) registra valor, descrição, categoria e data. A API usa `message.date` como instante da compra; quando a data não vem no update, usa a hora UTC atual. O instante é persistido em UTC.

`Expense.Create` exige valor positivo e finito, descrição preenchida e categoria definida no enum. Falhas retornam `ExpenseError`, sem mensagens. Construtores e setters são privados; não há alteração pública que contorne essas regras. O parsing apara a descrição; a entidade não acrescenta regra de tamanho máximo. O limite de 255 caracteres já existente no mapeamento EF permanece. A materialização de registros legados preserva campos e IDs, inclusive dados que não passariam pela criação atual, sem limpeza ou nova migration.

As categorias válidas são `Educacao`, `Lazer`, `Lanches`, `Uber`, `Mercado`, `Moto`, `Compras`, `Outros`, `Estetica`, `Limpeza` e `Saude`. O código normaliza o texto de entrada removendo acentos, espaços, pontuação e diferenças entre maiúsculas e minúsculas. Essa normalização não cria sinônimos para as categorias.

No registro por foto, a aplicação recebe totais explícitos em `decimal`, exige centavos exatos e verifica a conversão para o `double` existente antes de criar `Expense`. Não arredonda preço inválido nem calcula quantidade por preço. A restrição de descrição a 255 caracteres é validada pelo handler da foto sem acrescentar regra global à entidade ou alterar `/compra`. Só a descrição escolhida é persistida; o original da IA é transitório. Linhas iguais continuam distintas. O conjunto elegível usa uma operação atômica, e somente commit confirmado autoriza apresentar os IDs como registrados. Erros locais rejeitam apenas seus itens; nome original ilegível, valor ausente/incerto, não positivo, fração adicional de centavo ou campos inválidos têm motivos explícitos. Dúvida apenas na interpretação mantém o original legível. Sem elegíveis, não há tentativa de gravação.

Na conferência da nota, as bases distintas são o total geral confiável, a soma dos itens elegíveis extraídos e a soma das despesas confirmadas. As diferenças são total geral menos soma elegível e soma elegível menos total registrado, preservando sinal. Cada valor `double` confirmado é normalizado para duas casas antes da soma decimal, removendo apenas resíduos binários. Um centavo real continua sendo divergência. Ausência/invalidade do total geral torna a conferência impossível, sem impedir o registro dos itens válidos; divergência também não bloqueia nem ajusta valores. Totais iguais não comprovam leitura completa nem apagam rejeições. Em commit incerto, o total registrado é desconhecido, nunca zero; a conferência não pode ser declarada consistente sem essa base. O registro parcial por rejeições não é aplicação parcial da transação.

A confirmação financeira depende do resultado do commit, não da entrega do relatório. Falha anterior à gravação ou rollback comprovado permite afirmar que nada foi salvo; timeout/cancelamento durante commit, isoladamente, não permitem essa conclusão. Depois da confirmação, falha de avaliação, apresentação ou envio não desfaz despesas nem autoriza repeti-las automaticamente. Cada envio/reentrega é independente e pode duplicar registros, sem memória de importações; `/listar` é a conferência manual aceita.

## Ciclo de faturamento e datas

O ciclo começa no dia 15 e termina no dia 14 do mês seguinte. A regra usa a data de negócio no fuso `America/Sao_Paulo`.

Em `/listar MM/YY`, `MM/YY` indica o mês em que o ciclo começa: `/listar 04/26` corresponde a 15/04/2026 até 14/05/2026. Sem período explícito, `/listar` usa a data da mensagem para escolher o ciclo. Em `/limite`, o ciclo atual é calculado a partir do relógio da aplicação.

Filtros com datas explícitas aceitam os dois dias informados. As consultas usam o intervalo UTC `[início, fim exclusivo)`: incluem compras com `DateUtc >= início` e excluem aquelas com `DateUtc >= fim exclusivo`. `DateTimeConverter` calcula o início do dia seguinte ao último dia no calendário de São Paulo e só então converte esse limite para UTC, respeitando mudanças históricas de offset. Não acrescenta um dia depois da conversão UTC.

No ciclo de 15/04 a 14/05, o fim exclusivo da consulta é o início de 15/05 em São Paulo. As datas apresentadas nos cabeçalhos e alertas continuam inclusivas. A listagem conserva a ordenação decrescente recebida do repositório e exibe o instante UTC de cada compra sem conversão para São Paulo: por exemplo, uma compra de 15/05/2026 às 02:59 UTC ainda pertence ao dia 14/05 no calendário de negócio e aparece como `15/05 02:59`.

## Períodos e totais do modo IA

O modo `/ai` consulta totais e contagens com referência fixa na data original da mensagem. O fallback sem data captura uma única vez o relógio UTC. Datas de negócio usam São Paulo, convertendo cada limite local para UTC com seu offset histórico. Uma meia-noite inexistente por horário de verão usa o primeiro instante válido daquele dia; em ambiguidade, usa o primeiro instante correspondente.

As ferramentas aceitam `billing_cycle` com `offset` inteiro relativo ao ciclo da mensagem: `0` é o atual, `-1` é o passado e `-2` é o anterior ao passado. A aplicação calcula cada ciclo de 15 a 14 e seus limites UTC; o modelo não precisa deduzir as datas de ciclos mais antigos. Não há janela histórica fixa: o deslocamento deve apenas caber no calendário representável, inclusive o fim do ciclo. `current_cycle` e `previous_cycle` continuam como aliases sem campos adicionais. `current_period` em uma comparação é o primeiro período solicitado, que pode ser um ciclo já encerrado; não força o ciclo em andamento.

Ciclo atual segue a regra de 15 a 14 e usa corte inclusivo no instante da referência. Ciclo anterior é completo, com fim exclusivo no início do ciclo atual. Mês de calendário explícito respeita o mês solicitado; sem ano, usa o ano local da mensagem. Última semana são os sete dias completos anteriores a hoje. Intervalos explícitos têm datas inclusivas e consulta com fim exclusivo no início do dia seguinte. Para períodos em andamento, o fim efetivo é a referência inclusiva; períodos inteiramente futuros têm cobertura observada vazia. Todo o histórico anterior à referência é consultável sem início artificial. O resultado leva limites pedidos, limites observados, fuso e indicação de andamento.

A agregação no banco considera todo o conjunto filtrado, sem paginação. Conta registros separadamente da soma, distinguindo ausência de registros e soma zero. Registros legados com valores não positivos/não finitos, categoria inválida ou descrição vazia não são alterados ou descartados: produzem indicação de dados não confiáveis, sem soma apresentada como válida. Soma não finita também é recusada. Valores monetários confiáveis são arredondados para dois decimais com empate para o par e formatados em pt-BR pela aplicação; a IA não calcula somas. O modo não escreve despesas nem limites.

Distribuições usam as categorias existentes, ordenadas por soma decrescente e categoria na ordem do catálogo em empates. Participações dividem a soma bruta do grupo pela soma bruta de todo o conjunto filtrado e multiplicam por 100; exigem base positiva e dados confiáveis. Valores e percentuais são arredondados apenas no resultado, com duas casas e empate para o par, preservando `double`/`double precision`.

Séries agrupam as datas locais de São Paulo por dia, semana de segunda a domingo ou mês de calendário, com offsets históricos e ordem cronológica. O período consultado continua seguindo seu próprio significado: um ciclo de 15 a 14 não muda a definição dos meses da série. Grupos nas fronteiras informam cobertura local/UTC e indicação de parcial. Buckets sem registros são omitidos, com semântica explícita de zero registros e sem inferir gastos reais; nenhum grupo com registros é truncado.

A média diária usa soma bruta / quantidade de dias de calendário no intervalo observado, incluindo dias sem registros. Hoje conta como um dia completo no denominador, mas é informado como parcial; dias futuros não entram. Em todo o histórico, o início é a data local do primeiro registro que atende aos filtros (`MIN(data)` real); sem registros, não há base temporal. Intervalo conhecido sem registros tem média diária zero com estado de ausência. Média por despesa usa a quantidade de registros filtrados; média por dia com registros usa a quantidade de datas locais distintas com registros filtrados. Denominador zero produz estado sem base e valor nulo, sem divisão. Dados legados não confiáveis ou resultados não finitos não produzem média válida. A ferramenta informa soma, denominador, definição e cobertura. Quando combinada com agrupamento, a média é sempre de todo o conjunto filtrado, não de cada bucket; para média de uma categoria, aplica-se o filtro de categoria.

A investigação de despesas individuais compartilha períodos e filtros das consultas agregadas. Descrição é trecho literal sensível a maiúsculas; não representa categoria inferida. Faixas de valor são finitas e inclusivas (inclusive com apenas um limite), excluindo valores legados não finitos de ambas as ferramentas com semântica explícita. Sem faixa, esses registros são preservados e sinalizados; no ranking por valor aparecem após os finitos, sem valor numérico inventado. Data ou valor ordenam em ambas as direções e ID crescente desempata. Uma página é apenas parte do filtro, sem autorizar cálculos gerais sobre a amostra; não há snapshot entre páginas.

## Comparações e cenários no modo IA

No modo IA, comparações usam diferença atual menos anterior e variação da diferença sobre o anterior positivo, distintas do percentual atual/anterior dos alertas. O padrão entre ciclo em andamento e ciclo encerrado alinha o dia ordinal a partir do dia 15 e o horário local da referência. No 10º dia às 09h, ambos são observados até o 10º dia às 09h, com corte inclusivo; os filtros alinhados alimentam totais, categorias, métricas normalizadas e contribuições de despesas. Se o ciclo encerrado tiver menos dias, ambos são limitados ao dia comum, com indicação explícita. Os dias e denominadores são calculados pelo fim efetivamente observado, inclusive no ciclo histórico. `today_partial` identifica o corte em hoje; `last_day_partial` também identifica o último dia parcial histórico.

Datas explícitas e dois ciclos encerrados preservam seus intervalos, assim como o modo `full_periods` quando o usuário pede períodos integrais. O modo `matched_cycle_days` exige um ciclo em andamento e outro encerrado; aliases explícitos também seguem esse padrão. No horário histórico inexistente, usa-se o primeiro instante válido seguinte; em horário repetido, a primeira ocorrência, preservando a referência original do ciclo atual. O alinhamento é por calendário e relógio local, e não por frações de dia ou duração UTC fixa. Duração efetiva em horas e dias de calendário para médias são bases diferentes; não há normalização silenciosa de totais.

Ausência de registros é um estado próprio; atual vazio com anterior positivo admite −100% dos registros, sem afirmar conhecer gastos reais. Contribuições incluem categorias que aumentaram ou reduziram, em valores e pontos percentuais sobre o total anterior. Despesas selecionadas contribuem apenas nos períodos/filtros aos quais pertencem; uma despesa em ambos tem diferença zero, sem inferência causal. Percentuais exigem base anterior positiva e confiável, e todos os cálculos usam valores brutos antes do arredondamento. Os alertas dos comandos legados continuam comparando com o ciclo anterior completo.

Cenário de economia no modo IA é hipótese de redução percentual sobre o total do conjunto filtrado, com base e percentual assumido explícitos; não é alteração de despesa/limite, previsão ou juízo de necessidade. Limites podem ser lidos pela IA como configuração atual, sem inferir renda ou orçamento completo e sem operações de escrita.

## Limites por categoria

Há no máximo um limite por categoria. Um valor positivo define ou atualiza o limite; `0` remove o existente. A consulta e o progresso após uma compra usam os gastos daquela categoria no ciclo corrente.

`CategoryLimit.Create` exige categoria definida no enum e valor positivo e finito; zero, negativos, `NaN` e infinitos retornam erro tipado de domínio. A entidade não tem construtor nem setters públicos. `UpdateAmount` valida categoria e novo valor antes de alterar e retorna erro tipado em caso de falha, preservando o estado anterior. Materializar um registro legado não limpa ou transforma seus dados. O handler interpreta zero como remoção, sem criar uma entidade com esse valor; remover um limite inexistente preserva a confirmação. Ausência de limite em uma consulta é um estado normal.

O limite é ultrapassado quando o total gasto é maior que o limite. Atingir exatamente o valor definido ainda não conta como ultrapassagem.

`EvaluateProgress(totalSpent)` é uma avaliação pura sobre o total fornecido, sem acesso a repositórios. Retorna categoria, limite, gasto, percentual inteiro e indicação de ultrapassagem. O percentual mantém `Math.Round(totalSpent / amount * 100)` com arredondamento de empate para o par. `/limite` e o registro de compra usam essa avaliação.

## Alertas de gasto

Após registrar uma compra, o código compara o total do ciclo atual com o total do ciclo anterior completo. Ele considera os limiares de 125%, 150% e 200%, e emite o nível mais alto cruzado por aquela compra. Sem gasto positivo no ciclo anterior, não há base para alerta.

Os alertas são calculados a partir dos totais antes e depois da compra. O sistema não persiste um estado de alertas já enviados.

Após commit confirmado de uma nota, o progresso da categoria e o alerta são avaliados uma única vez para o lote efetivamente salvo, usando o ciclo do timestamp original da mensagem. Itens rejeitados não entram no valor do lote nem no total registrado. A aplicação compartilha a mesma leitura do ciclo atual entre progresso e alerta e consulta separadamente o ciclo anterior completo; as fronteiras seguem o calendário de São Paulo e o fim UTC exclusivo.

Fotos reutilizam `CategoryLimit.EvaluateProgress` e `SpendingAlertPolicy`, com o maior limiar cruzado entre 125%, 150% e 200%. Para esse fluxo, cada valor consultado é normalizado para centavos antes da soma decimal; o total anterior à nota desconta somente a soma confirmada. Os três totais são enviados à política na mesma escala de centavos, evitando perda de fronteira por representação binária (por exemplo, 0,10 → 0,15 corresponde a 150%). Isso também evita falsa ultrapassagem ao somar 0,10 e 0,20 contra limite de 0,30. Os cálculos e mensagens de `/compra` permanecem com a semântica existente.

Ausência de limite ou base positiva anterior é um resultado normal, sem aviso de falha ou percentual inventado. Falha de consulta ou preparação financeira depois do commit gera aviso de avaliação indisponível, mantendo IDs, valores, rejeições e conferência já preparados. A aplicação não repete nem compensa a gravação, e uma falha de alerta não significa que nada foi salvo.

O handler reutiliza a mesma leitura do ciclo atual para progresso de limite e alerta e consulta o ciclo anterior separadamente. A comparação de cada categoria distingue ausência de gastos nos dois períodos, gasto atual sem histórico comparável e comparação com base anterior positiva. Somente a última calcula percentual e diferença; categorias sem base não causam divisão por zero. O percentual apresentado é o gasto atual como porcentagem do anterior, mantendo `Math.Round`.
