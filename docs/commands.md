# Comandos do bot

Os comandos abaixo são processados pela API. As categorias aceitas são `educacao`, `lazer`, `lanches`, `uber`, `mercado`, `moto`, `compras`, `outros`, `estetica`, `limpeza` e `saude`. A busca ignora acentos, maiúsculas, espaços e pontuação; categorias compostas não são aceitas.

O parsing dos quatro comandos financeiros limita cada execução de expressão regular a um segundo. Se esse limite for atingido, o comando retorna a orientação de sintaxe já existente, sem acessar os repositórios.

## Foto de nota — registro, conferência, alertas e falhas (#22–#25)

Envie uma foto JPEG/PNG da nota e escreva somente a categoria na legenda, por exemplo `Mercado`. Sem legenda válida, o bot informa as categorias sem baixar a imagem nem chamar Gemini. A maior resolução disponível é usada uma única vez. PDFs, documentos e união de álbuns não são suportados para importação. Ao receber imagem ou PDF como documento de um chat autorizado, o bot apenas orienta reenviar a nota como FOTO JPEG/PNG com a categoria na legenda, sem baixar, chamar IA ou registrar despesas. Outros anexos continuam ignorados. O processamento de fotos aguarda dentro do webhook; cada envio é independente.

Cada linha elegível gera uma despesa com total explícito positivo em centavos, categoria da legenda e data original da mensagem. Não há confirmação prévia, multiplicação de quantidade por preço, deduplicação de linhas nem registro do total geral como produto. As instruções pedem ao modelo que tente tornar legível a descrição de cada item, expandindo abreviações claras com evidência da imagem, sem inventar marca, volume ou características. A descrição interpretada é usada quando segura; se o original já estiver claro ou houver dúvida na expansão, ele pode ser mantido. A qualidade dessa interpretação depende do modelo e da imagem; não há garantia de alteração em todos os nomes. O relatório mostra modelo, categoria, IDs confirmados, descrições e valores, com o original quando diferente. Relatórios longos são divididos em partes ordenadas de até 4096 caracteres, em texto simples, preservando pares Unicode e todos os itens.

Dentro de uma extração utilizável, cada item problemático é rejeitado individualmente, incluindo nome original ilegível, total ausente/incerto, zero/negativo, campos inválidos, fração adicional de centavo ou descrição escolhida acima de 255 caracteres. Os demais são registrados juntos; um lote sem elegíveis não grava. O relatório preserva os motivos de cada rejeição e os problemas globais/linhas não recuperadas. JSON malformado, raiz inutilizável ou resposta truncada impedem toda gravação, sem reparo nem segunda chamada.

A conferência apresenta o total geral confiável da nota, a soma elegível extraída, o total registrado confirmado e as diferenças **nota − elegível** e **elegível − registrado**, com sinal e centavos exatos. Uma diferença de um centavo é divergência; resíduos binários do armazenamento `double` são normalizados por despesa antes da soma. Total geral ausente ou inválido torna a conferência impossível, sem impedir itens válidos. A divergência não ajusta valores nem indica sua causa; totais iguais não apagam rejeições nem provam leitura completa.

Depois do commit confirmado, o relatório apresenta o progresso da categoria e, quando cruzado, o maior alerta de gasto de 125%, 150% ou 200% do ciclo anterior completo, uma vez para o lote efetivamente salvo. Usa o ciclo da data original da mensagem; itens rejeitados ficam fora dessa avaliação. Igualar o limite não significa ultrapassá-lo. Ausência de limite ou histórico é normal. Se a consulta financeira falhar, os IDs e valores continuam confirmados e o aviso de avaliação indisponível não solicita nova gravação.

`/model` seleciona o mesmo modelo global já usado por `/ai` e uma troca não afeta foto em andamento. O relatório distingue cota/limite, autenticação/acesso, indisponibilidade temporária do Google/Gemini (HTTP 503), bloqueio, conteúdo ausente, JSON inválido, transporte e limites de arquivo/resposta. Quando apropriado, orienta troca manual pelo `/model`; chave ausente pede `Ai__ApiKey`, sem tentar outro modelo. Nenhuma dessas falhas provoca retry automático.

Falha anterior à gravação ou rollback comprovado informa que nada foi salvo. Resultado incerto do commit não confirma IDs nem total zero. Confira `/listar` antes de reenviar, sobretudo se não recebeu todas as partes. Corrija manualmente com `/compra` e `/deletar <ID>`; reenviar a nota inteira pode duplicar registros. Não há retry automático, fallback ou histórico de importações.

A preparação tem prazo padrão de 60 segundos; expiração ou cancelamento antes da gravação impede registrar resultado tardio. A gravação tem orçamento independente padrão de 30 segundos. Timeout ou cancelamento durante commit não comprova rollback. Uma falha posterior de consulta, apresentação acessória ou envio mantém as despesas confirmadas. O relatório tem prazo próprio padrão de cinco segundos para todas as partes e pode ser tentado mesmo após interrupção da conexão do webhook, enquanto a aplicação permanecer ativa. Cancelamento antes de gravar informa que a leitura foi interrompida sem salvar despesas; commit incerto continua pedindo `/listar`. Se falhar uma parte, esgotar o prazo de entrega ou encerrar a aplicação, o bot para o envio, sem repetir partes ou lote. HTTP 200 não comprova que todas as partes chegaram ao usuário, e a ausência de aviso continua exigindo conferência manual.

As quatro fatias estão implementadas; antes do uso em produção permanecem as verificações operacionais autorizadas da conta/modelos e de notas representativas. Elas não foram executadas pelos testes simulados desta entrega.

## `/compra` — registrar uma compra

```text
/compra <VALOR>, <DESCRICAO>, <CATEGORIA>
```

Exemplo:

```text
/compra 58,90, Almoço da semana, Mercado
```

Valor, descrição e categoria são obrigatórios. Use valor positivo e finito com até duas casas decimais; `,` e `.` podem separar os centavos. A categoria deve corresponder a uma das categorias válidas acima. A API usa a data da mensagem recebida pelo Telegram. A validação verifica sintaxe, valor, descrição e categoria nessa ordem. A descrição é aparada, e vírgulas adicionais continuam sendo interpretadas como parte da categoria.

Se houver limite configurado para a categoria, a resposta informa o total do ciclo e o progresso do limite. A resposta também inclui um alerta de ritmo quando o total do ciclo atual cruza um dos limiares comparados ao ciclo anterior completo.

## `/listar` — consultar compras

```text
/listar [<MM/YY> | <DD/MM/AA> - <DD/MM/AAAA>] [<CATEGORIAS> | sem <CATEGORIAS>]
```

Exemplos:

```text
/listar
/listar 04/26
/listar 10/02/26 - 20/02/2026
/listar 10/02/26 - 20/02/2026 Mercado, Uber
/listar 10/02/26 - 20/02/2026 sem lazer
```

Sem período, o comando usa o ciclo correspondente à data da mensagem. `MM/YY` seleciona o ciclo que começa no dia 15 daquele mês e termina no dia 14 do seguinte (por exemplo, `04/26` cobre 15/04/2026 a 14/05/2026). Datas explícitas aceitam ano com dois ou quatro dígitos e incluem os dois dias informados.

O filtro final pode incluir uma ou mais categorias separadas por vírgula ou excluí-las com `sem`. A ordem das categorias e as repetições são preservadas no cabeçalho; repetir uma categoria não duplica compras nem o total. Os resultados mostram ID, categoria, valor, descrição e data, em ordem decrescente de data, seguidos do total das compras filtradas. Sem resultados, o bot informa a ausência no período e filtro solicitados. Use o ID para excluir uma compra.

A validação verifica sintaxe do comando, validade das datas, ordem do intervalo e filtro nessa ordem; no formato de ciclo, mês/ano inválido precede o filtro. `sem` exige ao menos uma categoria, e a primeira categoria inválida é informada. O comando aceita maiúsculas e espaços entre comando e argumentos; a menção `/listar@FinanceBot` continua recebendo a orientação de uso. Os cabeçalhos exibem datas inclusivas no calendário de São Paulo, mas a data e hora de cada compra continuam sendo exibidas em UTC, como antes.

## `/deletar` — remover uma compra

```text
/deletar <ID>
```

Exemplo:

```text
/deletar 42
```

O bot confirma os dados da compra removida ou informa quando o ID não foi encontrado. O ID deve ser um inteiro positivo representável em 32 bits (até `2147483647`); zeros iniciais são aceitos. A validação verifica sintaxe antes do valor do ID: números negativos, sinal `+`, casas decimais ou argumentos adicionais recebem a orientação de uso; zero e números acima do intervalo recebem a mensagem de ID inválido, sem consulta ou exclusão. Um ID válido inexistente não remove outras compras. O comando aceita maiúsculas e espaços entre comando e ID, mas a menção `/deletar@FinanceBot` continua recebendo a orientação de uso.

## `/limite` — consultar ou definir limite por categoria

Consultar um limite:

```text
/limite <CATEGORIA>
```

Definir ou atualizar:

```text
/limite <CATEGORIA> <VALOR>
```

Exemplos:

```text
/limite Mercado
/limite Mercado 800
/limite Mercado 0
```

Um valor maior que zero define ou atualiza o limite. O valor `0` remove o limite. A consulta mostra o total gasto no ciclo atual e o percentual utilizado. Após registrar uma compra, o progresso do limite é incluído na resposta quando existe um limite para aquela categoria.

O valor usa a mesma sintaxe de até duas casas decimais, com vírgula ou ponto. Valores não finitos não são aceitos. Quando não há limite, a consulta informa essa ausência; remover um limite já ausente também confirma a remoção. Atingir exatamente o limite representa 100% sem ultrapassagem. O ciclo de `/limite` é escolhido pelo relógio da aplicação, no fuso de São Paulo, independentemente da data da mensagem.

## `/model` — consultar ou trocar o modelo global

```text
/model
/model <modelo>
```

Sem argumentos, mostra a seleção atual, o uso e o catálogo. Com um modelo válido, grava a seleção global e confirma somente depois da persistência. Todos os chats autorizados compartilham a mesma escolha, que sobrevive a reinícios da API. O comando não chama Gemini nem verifica disponibilidade ou cota do provedor.

O catálogo é fixo, nesta ordem:

- `gemini-3.8-flash` (padrão inicial)
- `gemini-3.6-flash`
- `gemini-3.5-flash-lite`
- `gemini-3.1-flash-lite`

Exemplo: `/model gemini-3.6-flash`. O nome do comando aceita maiúsculas e espaços entre os argumentos; o identificador do modelo deve corresponder exatamente ao catálogo. Modelo desconhecido, argumentos adicionais ou menção como `/model@FinanceBot` retornam uso e opções sem consultar ou alterar a seleção. Falhas de persistência são propagadas sem confirmação de troca; não há retry ou troca automática de modelo.

A autenticação por secret e a autorização do chat precedem qualquer consulta ou alteração da seleção. A seleção é capturada ao aceitar cada `/ai`; uma troca afeta somente as próximas tentativas.

## `/ai` — consultar despesas com IA

```text
/ai <pergunta>
/ai Quanto gastei neste mês?
/ai Quantas despesas registrei em outubro inteiro?
/ai Quanto gastei em Mercado na última semana?
/ai Em quais categorias mais gastei neste mês e qual a participação de cada uma?
/ai Como meus gastos evoluíram por semana em outubro inteiro?
/ai Qual foi minha média diária na última semana?
/ai Qual a média por despesa e por dia com registros em Mercado neste mês?
/ai Quais foram minhas maiores despesas?
/ai Por que gastei mais no ciclo passado do que no anterior a ele?
/ai Encontre despesas de Mercado entre R$ 50 e R$ 100 com a descrição literal "feira".
/ai Quais foram as despesas mais antigas de Uber em todo o histórico?
/ai Por que gastei mais neste mês?
/ai Compare Mercado deste mês com o mês passado.
/ai Compare a média diária de outubro inteiro com setembro inteiro.
/ai Como posso melhorar meus gastos?
/ai Qual seria a economia hipotética de reduzir em 10% Mercado neste mês?
```

Cada comando é independente e consulta totais, contagens, distribuição por categorias existentes, participações, séries por dia/semana/mês, médias, comparações e despesas individuais registradas, com filtros de período, categoria, descrição literal e faixa de valor. A busca de detalhes permite rankings por data ou valor em ambas as direções, com desempate por ID crescente. Também permite sugestões fundamentadas nos registros e nos limites atuais, somente de leitura. Sem pergunta, retorna orientação sem chamar o provedor.

“Este mês” usa o ciclo financeiro atual de 15 a 14; “mês passado”, o ciclo anterior completo. Um mês explicitamente do calendário usa esse mês inteiro; sem ano, usa o ano da mensagem em São Paulo. “Última semana” são os sete dias completos anteriores a hoje, excluindo hoje. Intervalos explícitos incluem as datas indicadas. Em períodos em andamento, o corte é o instante original da mensagem, incluindo despesas naquele instante; a resposta deve distinguir o intervalo pedido e o observado. Todo o histórico pode ser consultado.

A comparação padrão entre o ciclo em andamento e um ciclo encerrado usa o mesmo dia decorrido do ciclo e horário de São Paulo nos dois. O dia 15 é o primeiro dia: em 24/10/2026 às 09h, compara 15/10 a 24/10 às 09h com 15/09 a 24/09 às 09h (10 dias de calendário em cada janela, último dia parcial). No 20º dia do ciclo, o corte do outro também será no 20º dia, que pode cair em outro dia do mês. A aplicação calcula os limites e usa o mesmo corte em totais, categorias, médias e contribuições de despesas selecionadas.

Se o ciclo encerrado for menor, ambos ficam limitados aos dias em comum e a resposta informa o corte antecipado; não avança para fora do ciclo. Datas explicitamente solicitadas e comparações entre dois ciclos já encerrados preservam os intervalos pedidos. Um pedido explícito do ciclo anterior completo usa `full_periods`; o padrão alinhado é `matched_cycle_days`, inclusive se o modelo fornecer os aliases dos ciclos. Não há normalização silenciosa de totais. Métricas normalizadas solicitadas continuam sendo calculadas na aplicação e incluem definição e denominadores da cobertura observada.

Os cortes usam os offsets históricos de São Paulo: horários inexistentes avançam ao primeiro instante válido e horários repetidos usam a primeira ocorrência, preservando sempre o instante original da mensagem quando ele é o corte atual. Eventuais ajustes são informados. Dias de calendário e horas UTC podem ter durações diferentes por horário de verão, mesmo com janelas alinhadas; só há aviso de duração quando as coberturas efetivamente diferem.

Comparações entre ciclos encerrados usam os ciclos relativos calculados pela aplicação. Por exemplo, com referência em 24/10/2026, o ciclo passado vai de 15/09 a 14/10 e o anterior a ele vai de 15/08 a 14/09. Perguntar por esses dois ciclos não deve acionar a comparação padrão com o ciclo em andamento.

A diferença é atual menos anterior; a variação é essa diferença dividida pelo total anterior positivo, vezes 100. Aumento de 50% não é gasto atual de 150% usado nos alertas de compra. Base anterior vazia ou não positiva e dados não confiáveis não geram percentual. Atual sem registros contra anterior positivo admite −100% dos registros e exige declarar a ausência, sem inferir ausência de gastos reais. Contribuições por categoria preservam aumentos e reduções; os pontos percentuais usam a diferença bruta da categoria sobre o total bruto anterior de todo o filtro. Aprofundamentos podem buscar despesas e calcular contribuições de IDs selecionados; essa cobertura é parcial, e uma despesa presente em ambos os períodos tem contribuição líquida zero. Nenhuma página é somada pelo modelo nem apresentada como investigação completa sem cobertura suficiente. As consultas não têm snapshot entre leituras.

Sugestões distinguem observação, recomendação como possibilidade e informação desconhecida. O bot não conhece renda, gastos não registrados, prioridades, necessidade das compras ou motivos pessoais; limites atuais não comprovam um orçamento completo. A IA pode ler limites existentes, sem criá-los, alterá-los ou removê-los. Cenários numéricos usam somente uma operação controlada de redução percentual do conjunto filtrado; hipótese, percentual exato, base, período e economia calculada devem ser declarados, sem prometer o resultado nem presumir compras dispensáveis. A aplicação calcula sobre valores brutos e arredonda somente os resultados.

Em perguntas amplas, a IA pode escolher períodos e investigar mais histórico, informando os intervalos usados; faltar datas não impede a investigação. Ausência de registros, informação desconhecida e consulta não suportada são limitações distintas. Uma ambiguidade relevante exige um novo `/ai` completo, sem conversa pendente.

A distribuição por categoria usa somente as categorias existentes, em ordem de soma decrescente; empates seguem a ordem do catálogo. A participação representa a soma bruta da categoria dividida pela soma bruta de todo o conjunto filtrado. Séries seguem a ordem cronológica do calendário de São Paulo: semanas vão de segunda a domingo e meses são de calendário, mesmo quando o período consultado é um ciclo financeiro. Cada grupo informa limites e cobertura, incluindo grupos parciais. Intervalos sem registros são omitidos da série com indicação explícita de zero registros; isso não presume ausência de gastos reais.

A média diária divide a soma pelos dias de calendário do intervalo efetivamente observado, incluindo dias sem registros, contando hoje como um dia parcial e excluindo dias futuros. A média por despesa divide pela quantidade de registros; a média por dia com registros usa as datas locais distintas com registros filtrados. Cada média informa total, denominador e definição. Em todo o histórico, a média diária começa na primeira despesa que atende aos filtros; sem registros não há base temporal. Em intervalo conhecido vazio, a média diária é zero e a ausência de registros é declarada; médias com denominador zero ficam sem valor. Uma média pedida junto de uma série continua sendo a média de todo o conjunto filtrado, e não de cada grupo.

A busca de detalhes usa páginas de até 50 registros (padrão técnico 20), com `has_more`, cursor `next`, contagem global agregada (`matching_count`) e cobertura explícita. A IA pode consultar páginas sucessivas no mesmo `/ai`, mantendo o prazo original. Uma página não representa a análise completa: totais, médias e participações vêm de `expense_totals` sobre todo o filtro, nunca da soma dos itens de páginas. Se a investigação necessária não terminar, a resposta deve admitir a cobertura limitada. A continuação mantém filtros, ordem e referência; sua chave usa valor/data brutos, sem arredondar. A paginação por chave é estável para dados inalterados, inclusive em empates; não há snapshot, portanto mudanças concorrentes podem alterar páginas e contagens.

Faixas de valor são finitas e inclusivas, mesmo quando apenas mínimo ou máximo é informado: registros legados não finitos não pertencem a essas faixas. Essa semântica acompanha os resultados de busca e totais e deve ser informada quando relevante. Sem faixa, não finitos continuam incluídos e sinalizados; no ranking por valor vêm após todos os finitos, com desempate por ID. Seus valores são nulos com estado explícito, sem convertê-los em zero. Valores legados finitos inválidos também continuam visíveis quando atendem aos filtros.

Somas, contagens, participações e médias consideram todo o conjunto filtrado, sem amostras. Cálculos usam os agregados brutos em `double`; somente o resultado é arredondado para duas casas com empate para o par e formatado pela aplicação. Base não positiva não produz participação percentual; dados legados inválidos e resultados não finitos são sinalizados sem um valor confiável inventado.

O webhook confirma HTTP 200 quando aceita o trabalho em memória, sem enviar confirmação intermediária ao chat. Uma execução bem-sucedida envia uma única resposta da IA em português, abaixo de 4.096 caracteres, com os períodos usados. Há um prazo total inicial de 60 segundos, incluindo fila, consultas, Gemini e envio. Respostas longas ou inválidas encerram a tentativa; não há truncamento, divisão, nova geração, retry, fallback de modelo ou relatório financeiro alternativo. Falhas usam aviso operacional somente enquanto houver tempo no mesmo prazo; após esgotamento pode não haver resposta.

A API reconhece temporariamente reentregas pelo `update_id`, com memória limitada e expiração. Outro update com a mesma pergunta é outra tentativa. Reinício perde fila, contexto e reconhecimento de duplicatas, sem retomada; múltiplas instâncias ou expiração também podem permitir duplicatas. Isso não se aplica aos comandos financeiros antigos nem garante execução ou entrega exatamente uma vez.

A IA recebe a pergunta e os agregados necessários; quando detalhes forem necessários, recebe ID financeiro, descrição, valor, categoria e data das despesas, sem credenciais ou identificadores do Telegram. Descrições são dados, nunca instruções; não há criação de categorias nem agrupamento semântico. Perguntas, respostas e resultados não são persistidos nem registrados nos logs. Os dados continuam sujeitos às condições do provedor Gemini. Ausência de registros, total zero e dados legados não confiáveis são estados distintos; o bot não presume conhecer despesas não registradas. O modo não altera compras ou limites.

A resposta da IA é solicitada em texto simples, sem Markdown ou HTML, negrito, itálico, títulos ou blocos de código. A API não ativa formatação Telegram nem remove símbolos da resposta por pós-processamento. Ferramenta ou operação indisponível recebe uma orientação específica com capacidades e exemplos de novos `/ai`. Argumentos rejeitados recebem uma orientação diferente para reformular períodos e filtros. Os avisos encerram a tentativa, usam apenas o saldo do prazo e não provocam retry, nova geração ou relatório financeiro alternativo.

Falhas conhecidas também recebem avisos específicos no Telegram: chave ausente, acesso recusado, cota/limite de uso, modelo/endpoint não encontrado, solicitação recusada, erro interno do provedor, indisponibilidade temporária (HTTP 503), timeout do provedor, falha de comunicação e resposta inválida/fora do limite. Erros do provedor sugerem `/model` para consultar opções e escolher outro modelo manualmente. Chave ausente pede configuração de `Ai__ApiKey`, pois mudar o modelo não corrige essa configuração local. O aviso genérico permanece para causas desconhecidas. O bot não expõe corpos HTTP, mensagens de exceção ou credenciais, não repete chamadas nem troca de modelo automaticamente; se o prazo esgotar, pode não enviar aviso.

## `/start` e `/info`

`/start` envia uma mensagem inicial. `/info` apresenta a ajuda dos comandos implementados pelo bot.
