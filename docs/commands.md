# Comandos do bot

Os comandos abaixo são processados pela API. As categorias aceitas são `educacao`, `lazer`, `lanches`, `uber`, `mercado`, `moto`, `compras`, `outros`, `estetica`, `limpeza` e `saude`. A busca ignora acentos, maiúsculas, espaços e pontuação; categorias compostas não são aceitas.

O parsing dos quatro comandos financeiros limita cada execução de expressão regular a um segundo. Se esse limite for atingido, o comando retorna a orientação de sintaxe já existente, sem acessar os repositórios.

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

A autenticação por secret e a autorização do chat precedem qualquer consulta ou alteração da seleção. Esta etapa disponibiliza a configuração; o comando `/ai` ainda não está implementado.

## `/start` e `/info`

`/start` envia uma mensagem inicial. `/info` apresenta a ajuda dos comandos implementados pelo bot.
