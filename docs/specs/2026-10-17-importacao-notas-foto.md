# Importação de notas por foto e seleção de modelo

Data: 2026-10-17.

Status: entendimento funcional e fronteiras de teste confirmados pelo usuário; implementação não iniciada. Consolidação da discussão e da releitura do código no commit `2f543e8`. Substitui o rascunho anterior da importação de notas.

## Problem Statement

O usuário precisa cadastrar individualmente as despesas pelo Telegram, mesmo quando já possui uma nota fiscal ou cupom com todos os produtos e valores. Quer enviar uma foto e receber um relatório confiável do que foi salvo e do que precisa corrigir manualmente, sem revisar uma prévia ou confirmar o registro.

O uso esperado é pessoal, de aproximadamente uma foto por dia. A solução precisa ser simples de operar: sem fila, retomada automática ou histórico de importações. Se a resposta não chegar, o usuário consulta o `/listar`. Também precisa trocar o modelo de IA em execução quando houver problemas ou falta de cota, sem republicar a aplicação.

## Solution

Receber uma foto de nota com a categoria na legenda. A aplicação valida a categoria, baixa a melhor resolução disponível e envia a imagem ao Gemini uma única vez, sem histórico de conversa. A IA devolve descrições e totais explícitos das linhas, total geral quando legível e problemas de leitura. A aplicação valida os dados, registra automaticamente o conjunto de itens válidos em uma transação e apresenta os registros e rejeições.

A descrição registrada será uma interpretação legível do produto quando a IA conseguir identificar seu significado com segurança; caso contrário, será usado o nome original legível. O relatório inclui o original quando houver interpretação. Sem total explícito da linha, o item não é registrado: não calcular quantidade multiplicada por preço unitário.

O novo `/model` consulta e altera uma escolha global persistida, compartilhada por todos os chats autorizados. O catálogo inicial contém `gemini-3.8-flash`, `gemini-3.6-flash`, `gemini-3.5-flash-lite` e `gemini-3.1-flash-lite`, com `gemini-3.8-flash` como padrão inicial. A aplicação usará a modalidade gratuita, sem fallback ou retry automático.

## User Stories

1. Como usuário autorizado, quero enviar uma foto de uma nota, para cadastrar seus produtos sem digitar várias compras.
2. Como usuário, quero informar a categoria na legenda, para controlar a classificação de todas as despesas daquela foto.
3. Como usuário, quero aproveitar a normalização existente de categorias, para usar nomes com diferenças de acento ou maiúsculas.
4. Como usuário, quero receber as categorias válidas quando a legenda faltar ou estiver inválida, para corrigir o envio sem gerar despesas.
5. Como usuário, quero que o bot use a melhor resolução disponível da foto, para favorecer a leitura dos produtos e valores.
6. Como usuário, quero uma despesa por linha de produto, para consultar e excluir cada registro individualmente.
7. Como usuário, quero registrar o total da linha que já considera a quantidade, para evitar confundi-lo com o preço unitário.
8. Como usuário, quero rejeitar linhas sem total explícito legível, para evitar registrar valores calculados ou adivinhados.
9. Como usuário, quero descrições compreensíveis, para reconhecer os produtos no `/listar`.
10. Como usuário, quero preservar o nome original quando sua interpretação for incerta, para aproveitar uma linha cujo texto ainda seja legível.
11. Como usuário, quero que a IA não acrescente características sem evidência, para reduzir interpretações incorretas.
12. Como usuário, quero rejeitar itens cuja descrição original seja ilegível, para não cadastrar produtos sem identificação.
13. Como usuário, quero registrar os itens válidos mesmo que outros falhem, para aproveitar uma leitura parcialmente bem-sucedida.
14. Como usuário, quero que o registro seja automático, para não precisar confirmar cada nota.
15. Como usuário, quero salvar todos os itens aprovados juntos, para que uma falha de banco não deixe um lote parcialmente gravado.
16. Como usuário, quero usar a data original da mensagem, para que o tempo de processamento não altere a data ou o ciclo da despesa.
17. Como usuário, quero que categoria e data sejam determinadas pela aplicação, para que a IA não substitua minhas escolhas.
18. Como usuário, quero que o total geral seja usado apenas na conferência, para não cadastrá-lo como uma despesa adicional.
19. Como usuário, quero ver a soma válida extraída e a soma efetivamente registrada, para distinguir leitura de gravação.
20. Como usuário, quero ver as diferenças entre os totais em centavos, para identificar divergências financeiras reais.
21. Como usuário, quero receber os itens válidos mesmo com divergência de total, para decidir depois se alguma correção manual é necessária.
22. Como usuário, quero ser avisado quando a nota não tiver total legível, para entender que a conferência não foi possível.
23. Como usuário, quero ver o ID, a descrição e o valor de cada despesa salva, para localizar ou excluir um registro.
24. Como usuário, quero ver o texto original no relatório quando o nome for interpretado, para conferir a leitura da IA.
25. Como usuário, quero que a despesa contenha somente o nome escolhido, para manter o `/listar` legível.
26. Como usuário, quero ver os itens rejeitados e seus motivos, para cadastrá-los pelo `/compra` ou enviar outra foto.
27. Como usuário, quero receber o relatório completo em partes quando necessário, para não perder registros ou pendências por limite de mensagem.
28. Como usuário, quero receber limites e alertas uma vez por lote, para evitar várias notificações da mesma nota.
29. Como usuário, quero distinguir falha de extração de falha de gravação, para decidir quando reenviar.
30. Como usuário, quero manter a confirmação das compras quando apenas o alerta falhar, para não repetir despesas já registradas.
31. Como usuário, quero ser orientado a conferir o `/listar` quando o resultado da gravação for incerto, para não reenviar às cegas.
32. Como usuário, quero limitar a espera da preparação da foto, para não manter uma extração sem prazo.
33. Como usuário, quero que uma falha encerre aquela tentativa sem retry automático, para controlar os novos envios e o consumo da API.
34. Como usuário, quero que cada novo envio seja independente, para registrar uma foto sem comparação com notas anteriores.
35. Como usuário, quero consultar o modelo atual pelo `/model`, para saber qual opção processará minha próxima foto.
36. Como usuário, quero trocar o modelo sem republicar, para reagir a falhas e limites do provedor.
37. Como usuário, quero que a escolha do modelo sobreviva a reinícios, para não voltar involuntariamente à opção anterior.
38. Como usuário autorizado, quero compartilhar a seleção com os demais chats autorizados, para manter uma configuração única do bot.
39. Como usuário, quero escolher entre modelos de uma lista fixa, para evitar nomes arbitrários ou incompatíveis com a integração.
40. Como usuário, quero receber a sintaxe correta e as opções quando errar o `/model`, para corrigir o comando sem alterar a escolha atual.
41. Como usuário, quero preservar o modelo de uma extração já iniciada, para que uma troca concorrente afete somente as próximas fotos.
42. Como usuário, quero manter a escolha atual quando sua atualização falhar, para não receber uma confirmação falsa de troca.
43. Como usuário, quero encontrar o novo comando e o catálogo no `/info`, para consultar as opções sem depender de documentação externa.
44. Como usuário, quero que o menu e os guias reflitam o comportamento implementado, para configurar e usar o bot corretamente.
45. Como usuário, quero usar a modalidade gratuita, para experimentar a funcionalidade sem habilitar consumo pago.
46. Como usuário, quero que o bot não mantenha cópias das imagens ou da extração, para persistir apenas despesas e a configuração aprovada.
47. Como usuário, quero continuar usando `/compra`, `/listar`, `/deletar` e `/limite`, para preservar meu fluxo atual e corrigir registros.
48. Como responsável pelo bot, quero manter autenticação, autorização e logs sem segredos, para que a nova integração respeite as proteções existentes.

## Implementation Decisions

### Arquitetura e módulos

- Manter os três projetos de produção. A API referencia Domain e Infrastructure; Infrastructure referencia Domain e não referencia a API.
- Toda a integração Gemini fica na API, em um agrupamento próprio de integrações, separado dos comandos: `IInvoiceExtractionService`, seus contratos de entrada e saída, `GeminiInvoiceExtractionService` e opções do provedor. Não mover contratos de extração para Domain nem recriar Application.
- `RegisterExpenseInvoiceHandler` é o nome obrigatório do coordenador. Ele usa o contrato de extração, valida os dados, cria despesas pelo domínio, solicita a gravação do lote e prepara um resultado tipado. Não depende do SDK Gemini, de `HttpContext`, do sender ou de `DbContext`.
- Usar nomenclatura `Invoice`, não `Receipt`, nos tipos da funcionalidade. `InvoiceExtractionResult`, `InvoiceExtractionItem`, `InvoiceItemIssue`, `RegisterExpenseInvoiceResult` e `InvoiceProcessingResponseFormatter` expressam os papéis; pequenos tipos relacionados podem compartilhar um arquivo.
- A implementação Gemini concentra autenticação, HTTP, instruções, schema de resposta, erros do provedor e tradução para o resultado neutro de extração. Regras de aceitação financeira e decisões de persistência ficam no fluxo de aplicação.
- Domain continua protegendo a criação de `Expense` e as regras de categoria, ciclo, limite e alerta. Infrastructure implementa a persistência do lote e da configuração global. Preferir os recursos HTTP e JSON já disponíveis; não adicionar SDK, dispatcher, framework de Result, repositório genérico ou Unit of Work própria sem necessidade demonstrada.

### Entrada do Telegram

- Estender o DTO mínimo atual com foto e legenda, incluindo identificador do arquivo, dimensões e tamanho quando fornecido. Não usar metadados de mensagem como mecanismo de deduplicação nesta versão.
- Preservar a autenticação por secret e a autorização por chat antes de baixar arquivos, chamar Gemini, consultar configurações ou alterar o banco. Atualizações recusadas continuam com HTTP 401; chats não autorizados continuam ignorados com HTTP 200.
- O endpoint passa a distinguir texto de foto; uma foto válida não pode ser descartada pelo filtro atual de texto vazio. O router textual mantém seu `switch` e seu contrato atual; o fluxo de foto tem entrada própria e não passa pelo parser de `/compra`.
- Validar a legenda integral como categoria pelo `CategoryCatalog` antes de qualquer download ou chamada de IA. Legenda ausente ou inválida gera orientação e catálogo, sem registro nem extração. Não manter conversa pendente para receber a categoria depois.
- Selecionar a representação de maior resolução por dimensões, com desempate determinístico; não tratar as várias resoluções da mesma foto como várias notas. Baixar o arquivo usando a integração Telegram da API, validando o resultado de obtenção do arquivo.
- Uma foto por nota. Não juntar álbuns, várias páginas ou fotos sobrepostas. PDFs, imagens enviadas como documento e outros tipos de mídia não integram esta entrega; orientar o envio como foto quando aplicável.
- Usar o timestamp original em UTC e o conversor de datas existente para ciclos. Preservar o fallback atual para UTC corrente se o update não trouxer data; não solicitar data ao modelo nem usar a conclusão do processamento como nova data.

### Contrato de extração e descrição

- Fazer uma única chamada de extração por foto. Capturar o modelo selecionado no início da preparação e usá-lo até o fim daquela tentativa, sem estado de conversa, ferramentas de navegação, function calling de registro ou acesso do modelo ao banco.
- Solicitar resposta JSON com schema. O contrato contém uma lista de linhas identificadas, identificação da posição quando disponível, descrição original, descrição interpretada opcional, indicação de incerteza na interpretação, total explícito da linha opcional e problemas de leitura. Na raiz, conter total geral opcional e problemas da imagem ou de linhas não recuperadas. A categoria e a data não pertencem ao contrato da IA.
- Pedir totais efetivamente visíveis. Não multiplicar quantidade por preço unitário, ratear valores, deduzir um item pela diferença ou transformar subtotal e meio de pagamento em produto. Quantidade e preço unitário não são campos necessários ao contrato da primeira versão.
- A IA pode expandir abreviações e descrever o produto com base na evidência da imagem. Não acrescentar marca, volume ou características sem suporte. Quando a interpretação for incerta, preferir o original legível; dúvida apenas sobre a expansão não rejeita automaticamente esse item.
- Descrição original ilegível ou ausente e total da linha ausente, ilegível ou incerto tornam o item rejeitado. Não inventar texto para preencher esses campos. Distinguir dúvida de interpretação do nome de dúvida sobre o valor ou a leitura original.
- JSON malformado, resposta truncada, bloqueada ou raiz estruturalmente inutilizável impedem toda gravação. Dentro de uma lista utilizável, erros isolados de campos devem gerar rejeição daquele item, preservando os demais itens válidos. Não tentar reparar JSON livremente nem realizar uma segunda chamada de correção.
- JSON conforme schema não prova fidelidade à imagem. As instruções devem pedir que o modelo declare o que não leu, e a aplicação deve validar os dados independentemente. Não usar um percentual de confiança inventado como garantia de correção.

### Validação e dinheiro

- A aplicação exige descrição escolhida preenchida, total positivo válido, categoria válida e ausência de problema impeditivo para aquele item. Respeitar o limite existente de 255 caracteres na descrição persistida; rejeitar explicitamente um nome fora do limite, sem truncamento silencioso. `Expense.Create` continua sendo a proteção final do domínio.
- Usar `decimal` na extração, nos totais e nas diferenças. Valores das linhas devem representar centavos exatos; rejeitar frações monetárias adicionais em vez de arredondar um preço extraído. Normalizar formato numérico pelo contrato JSON, não pela cultura do processo.
- Converter para `double` somente ao construir a `Expense`. Conferir a representação de cada valor salvo em duas casas decimais antes de somar o total registrado, removendo apenas resíduos de representação binária. Essa normalização não autoriza mudar um centavo real nem migrar o schema financeiro.
- Calcular total da nota quando válido, soma dos itens elegíveis antes da gravação, soma efetivamente registrada e diferenças nota menos soma elegível e soma elegível menos soma registrada. Preservar o sinal e identificar as bases no relatório.
- Conferência consistente exige igualdade em centavos; qualquer diferença real é divergência. Sem total geral confiável, a conferência é impossível. Nenhum desses estados autoriza ajustar valores ou inferir a causa da diferença.
- Divergência ou total geral indisponível não bloqueiam itens individualmente válidos. Erros no total geral não invalidam, por si só, totais de linhas legíveis. Linhas rejeitadas e problemas globais permanecem visíveis, mesmo que as somas coincidam.
- Não deduplicar por descrição e valor; duas linhas iguais podem representar produtos legitimamente repetidos. Não cadastrar o total da nota como despesa.

### Gravação, limites e alertas

- Acrescentar uma operação explícita de inclusão de lote ao contrato existente de despesas. Não chamar `AddAsync` repetidamente, pois a implementação atual executa `SaveChangesAsync` em cada inclusão. Preservar essa operação unitária para `/compra`.
- A inclusão do lote usa uma única unidade transacional do EF/PostgreSQL e devolve os registros com seus IDs após confirmação. Se qualquer inclusão falhar com rollback conhecido, nenhuma despesa do lote é apresentada como salva. Um lote sem itens válidos não executa gravação.
- Registrar apenas a descrição escolhida, valor, categoria e data nos campos de `Expense` já existentes. O nome original e os problemas da extração ficam somente no resultado transitório e no relatório. Não criar vínculo persistido de importação nas despesas.
- Após commit confirmado, consultar os dados financeiros e calcular progresso e alerta uma vez para o lote. Reutilizar a leitura do ciclo atual e consultar o ciclo anterior separadamente. Para o limiar cruzado pelo lote, usar total atual antes e depois do valor efetivamente registrado, preservando a política existente.
- Se for necessária colaboração compartilhada para preparar os dados de alerta, extraí-la de forma localizada, preservando os testes e o comportamento de `/compra`. Não executar o handler de compra uma vez por item e não duplicar regras de limite ou limiares.
- Falha em consulta ou cálculo posterior ao commit gera aviso de alerta/progresso indisponível, mantendo a lista confirmada de despesas. Não transformar essa falha em nenhuma compra registrada, repetir gravação ou apagar os registros como compensação.

### Resultado e relatório

- O resultado tipado separa itens extraídos, itens rejeitados e despesas confirmadas, com ID e descrição escolhida. Contém categoria, modelo usado, totais e diferenças disponíveis, problemas, dados de alertas e próxima ação.
- Distinguir registro concluído, registro parcial por rejeição de itens, nenhuma despesa registrada e resultado da gravação desconhecido. A conferência consistente, divergente ou impossível é uma dimensão independente; sucesso na persistência não comprova leitura completa ou correta da nota.
- Em resultado de commit desconhecido, total registrado é desconhecido, não zero; IDs atribuídos antes da confirmação não são prova de persistência. Não apresentar itens incertos como registrados nem recomendar reenvio incondicional.
- O formatter não acessa banco nem recalcula regras financeiras. Exibir todos os registros confirmados com ID, nome legível ou original escolhido e valor. Quando houver descrição interpretada, exibir também o original no relatório. Mostrar rejeições com o motivo e identificar problemas de linhas que não puderam ser descritas sem inventar produtos.
- Exibir categoria, totais disponíveis, divergências e avisos de conferência ou alerta. Orientar correção pelo `/compra` e exclusão pelo `/deletar`; informar que reenviar a nota inteira pode repetir os itens já salvos.
- Dividir relatórios em partes ordenadas respeitando o limite de 4096 caracteres por mensagem, sem quebrar pares Unicode ou perder itens e problemas. Preferir texto simples; o conteúdo extraído não deve ser interpretado como marcação ou comandos. O sender pode ser usado para cada parte sem alterar a saída textual dos comandos existentes. [Limite oficial do Telegram](https://core.telegram.org/bots/api#sendmessage).

### Prazos, falhas e confirmação HTTP

- Processar dentro da requisição HTTP do webhook. Não usar fire-and-forget, canal em memória, worker, broker ou fila em PostgreSQL. Esta decisão aceita que queda da aplicação ou desconexão possa exigir intervenção manual.
- Aplicar prazo inicial configurável de 60 segundos à preparação: leitura da seleção, obtenção e download da foto, chamada única à IA e validação. Propagar cancelamento às operações e verificar o prazo antes de autorizar a gravação. Resposta tardia da IA não pode iniciar um registro após o cancelamento da preparação.
- Encerrar o prazo da preparação antes da gravação. Usar o timeout próprio do banco, proposto inicialmente em 30 segundos e configurável, sem herdar um prazo de preparação quase expirado. Desconexão, encerramento do host e falha de transporte continuam possíveis; não prometer execução durável nem commit garantido.
- Se o erro ocorrer antes de iniciar a gravação ou houver rollback comprovado, informar que nada foi registrado. Se o banco não permitir determinar o resultado do commit, informar incerteza e pedir conferência pelo `/listar`. Não atribuir rollback apenas ao recebimento de timeout ou cancelamento.
- Não fazer retry de extração, download, gravação, troca de modelo ou envio nesta funcionalidade. Distinguir erros de transporte, timeout, limite de uso, autenticação, bloqueio e resposta inválida do provedor. Usar a falha como diagnóstico; não trocar automaticamente de modelo ou de modalidade de cobrança.
- Falhas esperadas tratadas da foto recebem resposta explicativa quando possível e confirmação HTTP 200, evitando provocar deliberadamente reprocessamento de uma tentativa já resolvida. Preservar HTTP 401 de autenticação e a política vigente dos comandos textuais. Falhas inesperadas não devem ser mascaradas indiscriminadamente como sucesso.
- Depois de commit confirmado ou de resultado incerto já conhecido, falhas acessórias não devem lançar uma falha que solicite implicitamente nova execução do lote. Tentar enviar o relatório e registrar erros de entrega com campos seguros. O retorno HTTP e a gravação não garantem que o usuário recebeu todas as partes.
- Ausência de resposta não significa ausência de gravação. O mecanismo de conferência aceito é o `/listar`, sem comando de consulta de importações, compensação automática ou promessa de aviso após queda do processo.
- Não adicionar proteção por `update_id`, `message_id`, hash ou conteúdo. Reentrega da mesma mensagem e novos envios podem registrar despesas novamente; essa limitação foi aceita explicitamente.

### `/model`, catálogo e configuração persistida

- Acrescentar `/model` ao router textual, com handler que retorna resultado tipado e formatter dedicado, seguindo a organização atual. Sem argumentos, mostrar modelo atual e catálogo; com exatamente um identificador permitido, persistir a seleção e confirmar a alteração.
- Sintaxe inválida, identificador desconhecido ou argumentos extras mostram a forma correta e o catálogo, sem alterar o modelo atual. Aceitar espaços e normalização do nome do comando conforme o parser existente; os identificadores canônicos exibidos são os do catálogo, sem aliases ou URLs livres.
- O catálogo fixo da API contém os quatro modelos aprovados e declara `gemini-3.8-flash` como padrão inicial. Todos devem ser verificados contra imagem de entrada e o contrato JSON usado pela implementação antes da liberação. Modelos futuros entram por mudança de catálogo; o comando alterna entre os já cadastrados sem republicação. [Catálogo do provedor](https://ai.google.dev/gemini-api/docs/models).
- Manter uma única seleção global no PostgreSQL, compartilhada por todos os chats autorizados e preservada em reinícios. Acrescentar somente a tabela/configuração mínima para essa seleção, com identidade única e nome do modelo; não criar histórico, fila ou entidade de importação.
- Infrastructure oferece armazenamento de leitura e atualização da configuração, independente dos contratos de extração da API. A API usa a referência existente a Infrastructure para essa persistência; não inverter referências, introduzir um projeto de contratos ou deslocar o contrato de IA para Domain. Não expor `DbContext` ao handler para contornar essa separação.
- Sem seleção persistida, usar o padrão inicial; atualizações usam upsert atômico. Não sobrescrever uma escolha existente a cada startup ou migration. Leituras de `/model` e de novas extrações consultam a configuração persistida, evitando divergência com cache local. Atualizações simultâneas seguem a última gravação confirmada, sem controle distribuído adicional.
- Capturar a seleção uma vez por tentativa. Alterar `/model` não modifica chamadas em andamento. Atualização não confirmada não pode produzir mensagem de sucesso; falha conhecida preserva a escolha anterior, e resultado incerto pede nova consulta pelo próprio `/model`. Se uma seleção persistida deixar de pertencer ao catálogo em uma versão futura, informar a configuração inválida e permitir corrigi-la pelo `/model`, sem fallback silencioso.
- Não chamar Gemini para validar cada `/model`: o catálogo é a validação local. Estar na lista não garante cota ou acesso na conta. Quando a extração falhar, informar o modelo usado e orientar consulta/troca manual, sem tentar outro automaticamente.
- A seleção persistida é a única exceção aprovada à decisão de persistir apenas despesas nesta funcionalidade. Não há preferência por chat ou usuário, permissões adicionais de administrador, comando de edição de catálogo ou descoberta dinâmica de modelos.

### Arquivos, segredos e documentação

- Usar a API gratuita do Gemini e uma chave externa ao repositório, pelos mecanismos atuais de User Secrets e variáveis de ambiente. Nome do modelo é configuração, não credencial. Não ativar faturamento, fallback pago ou assinatura para compensar falta de cota. A disponibilidade efetiva continua sujeita às condições do provedor. [Modalidade gratuita](https://ai.google.dev/gemini-api/docs/pricing).
- Preferir imagem inline e em memória, sem upload persistente para Files API, sessões de conversa, cópia permanente ou nova tentativa. Descartar buffers, conteúdo extraído e descrição original após o processamento/envio. Eventuais temporários necessários devem ter limpeza garantida. A retenção do Telegram e do Google é externa à persistência do bot.
- Validar formato, tamanho declarado e tamanho real durante a leitura antes de chamar o modelo. Como parâmetros técnicos iniciais, propor JPEG/PNG, limite de 10 MiB por imagem, resposta do provedor de até 1 MiB e até 300 linhas identificadas, com limites configuráveis e erro explícito se excedidos; não truncar uma nota silenciosamente. Verificar o tamanho do corpo após codificação inline contra o limite do endpoint escolhido. Esses valores são limites da aplicação, não garantias da API externa.
- Validar opções locais e o catálogo na inicialização sem chamadas de rede. Não registrar token Telegram, chave Gemini, URLs com credenciais, imagem, corpo bruto, descrições e valores financeiros. Reaproveitar os logs estruturados de etapa, duração e tipo/status seguro, distinguindo registro e entrega; incluir `/model` entre os comandos reconhecidos nos logs.
- Uma migration nova adiciona apenas a seleção global. Preservar tabelas, colunas, categorias e tipos monetários atuais; não reescrever migrations aplicadas. Adaptar os testes de compatibilidade para reconhecer a adição intencional sem deixar de proteger as tabelas existentes.
- Na implementação, atualizar conjuntamente o guia de comandos, o guia de configuração e sua lista de `/setcommands`, `/info`, arquitetura, regras de domínio afetadas, glossário e guia de testes. `/info` inclui o uso de fotos, `/model` e os quatro identificadores selecionáveis, derivados do mesmo catálogo fixo, sem precisar consultar o banco. A seleção atual é consultada pelo `/model`.
- O menu do BotFather ganha a descrição de `model`; o guia explica a atualização manual do menu. Não registrar comandos novos em produção durante a escrita desta spec nem anunciar funcionalidade implementada antes da entrega.

## Testing Decisions

- Fronteiras confirmadas pelo usuário: priorizar o webhook HTTP existente com `WebApplicationFactory`, Gemini e Telegram simulados; usar PostgreSQL real em testes focados de atomicidade e configuração persistida; acrescentar unitários pontuais para JSON, valores e relatório.
- Um bom teste verifica mensagens recebidas, dados efetivamente gravados e efeitos externos, não a sequência interna de métodos privados, a quantidade de classes ou o texto exato do prompt. Evitar reproduzir os mesmos cenários em todas as camadas.
- Reutilizar `TelegramWebhookEndpointTests` como referência para autenticação, chats, banco de teste, saída Telegram capturada e logs seguros. Os cenários de foto atravessam DTO, seleção de resolução, legenda, download, handler, persistência e relatório pelo endpoint.
- A principal substituição nova é `IInvoiceExtractionService`, que retorna extrações controladas em testes de comportamento. Usar o `HttpMessageHandler` já adotado pelo projeto para testar o adaptador Gemini e os downloads sem chamadas reais. Não criar interfaces para todos os handlers ou formatters.
- Cobrir foto válida, legenda ausente/inválida sem chamada de extração, chat não autorizado, secret incorreto, escolha da maior resolução, falha de obtenção/download, formatos e limites de arquivo, cancelamento e preservação do timestamp na virada do ciclo.
- Cobrir totais explícitos, ausência de total sem cálculo alternativo, interpretação legível, fallback ao original por dúvida apenas no nome, original ilegível, valores ausentes/nulos/não positivos/inválidos, frações adicionais de centavo, descrição acima do limite e linhas iguais legítimas.
- Cobrir JSON válido, raiz inválida, JSON malformado, resposta truncada, ausência de conteúdo, bloqueio e item malformado dentro de lista utilizável. Verificar que problemas locais permitem salvar os demais itens e que erros globais impedem gravação. Categoria e data retornadas indevidamente pelo provedor não substituem os dados da aplicação.
- Testar centavos iguais, resíduo de `double` sem divergência real, diferença de um centavo, total geral indisponível/inválido, soma elegível distinta do total da nota e total persistido desconhecido. Conferência impossível não vira falha total; coincidência de totais não apaga rejeições.
- No PostgreSQL real, verificar lote salvo com IDs, rollback integral quando uma inserção falha, nenhuma gravação para lote vazio e leitura dos valores em outro contexto. Usar o pacote Testcontainers PostgreSQL já declarado ou um banco de teste explicitamente configurado. EF InMemory não comprova transações e não substitui esses testes.
- Cobrir erro antes de salvar, rollback conhecido, resultado de commit incerto, falha de consulta de limite/ciclos após commit e falha de envio de uma parte do relatório. Em commit incerto, usar falha controlada no limite de persistência para verificar a resposta, sem alegar simular todas as falhas físicas possíveis do banco.
- Verificar que prazo de preparação expirado impede iniciar a gravação, resultado tardio da IA é descartado e a gravação iniciada não herda o prazo quase esgotado. Usar tempo e respostas controlados, sem esperas reais de 60 segundos. Verificar uma única tentativa, sem retry ou fallback implícito.
- Verificar alertas e progresso por lote, maior limiar cruzado, ausência de base anterior, ciclo escolhido pela data original e preservação de `/compra`. Priorizar resultados financeiros e avisos visíveis; instrumentação pontual pode verificar que a extração não chama o fluxo completo uma vez por item.
- Verificar relatório completo, IDs somente após confirmação, original apenas na apresentação, descrição escolhida efetivamente salva, todas as rejeições e mensagens de até 4096 caracteres, inclusive com Unicode. Conferir ordem e ausência de itens perdidos ou duplicados entre partes.
- Cobrir `/model` sem argumentos, escolha válida, escolha inválida, sintaxe inválida, catálogo completo, persistência depois de recriar o host, seleção compartilhada por chats autorizados, falha de atualização e snapshot de uma extração durante troca concorrente. Confirmar ausência de chamada Gemini no comando e de alteração em entrada inválida.
- Confirmar que `/info`, catálogo, ajuda de erro e menu documentado descrevem o mesmo comando e as mesmas opções. Cobrir `/model` nos logs seguros e ausência de imagens, corpos e credenciais nos logs em nível detalhado.
- Testar uma reentrega como nova execução, registrando a ausência intencional de deduplicação; uma nova foto idêntica também continua independente. Não escrever um teste que prometa prevenção de duplicação.
- Referências adicionais existentes: `RegisterExpenseCommandHandlerTests`, testes de formatters, `TelegramMessageSenderTests`, `ExpenseRepositoryTests`, `PersistenceCompatibilityTests` e `DatabaseInitializationTests`. Preservar as regressões atuais e o retry de startup já existente, sem estendê-lo às operações desta funcionalidade.
- Na entrega da implementação, executar build, testes e publish de Release da solução/API, incluindo a suíte PostgreSQL adicionada, e reportar exatamente o que foi executado. Antes de habilitar registro automático real, avaliar amostras representativas para leitura e latência do modelo padrão; verificar os alternativos contra o mesmo contrato. Essa avaliação usa credenciais e imagens fornecidas no ambiente adequado, sem chamadas reais nos testes unitários.

## Out of Scope

- Implementação, alterações de runtime, deploy, criação de credenciais ou chamadas reais de inferência durante a elaboração desta spec.
- Confirmação prévia, prévia editável, estado aguardando confirmação, conversa de correção ou interface de edição de itens.
- QR Code, scraping fiscal, consulta de portais ou contorno de CAPTCHA.
- Várias fotos por nota, união de álbuns, PDFs e anexos como documento.
- Descontos, rateios, cálculo de total por quantidade/preço, ajustes automáticos de diferença e inferência de produtos faltantes.
- Fila, worker, mensageria externa, processamento durável, retomada, retry, fallback automático de modelo ou modalidade paga.
- Deduplicação de mensagem ou conteúdo, tabela/histórico de importações, armazenamento de foto/JSON/original e comando de consulta do processamento.
- Migração geral de dinheiro para `decimal`, mudança de categorias, regras de ciclos/limiares e refatoração ampla de comandos existentes.
- Catálogo dinâmico, identificadores arbitrários, seleção por chat, cache distribuído, controles de administrador adicionais e validação online a cada `/model`.
- Promessa de entrega garantida do relatório ou execução exatamente uma vez.

## Further Notes

- Vocabulário: um item identificado ainda não é uma `Expense`; total da nota, soma elegível extraída e total registrado são valores distintos. A descrição original é evidência transitória para o relatório, não um campo novo da despesa.
- A releitura confirmou que a entrada atual ignora fotos, `AddAsync` salva individualmente, o sender não divide mensagens e falhas de consulta após uma compra podem ocorrer com a despesa já persistida. A implementação deve integrar o novo fluxo sem atribuir ao comportamento atual garantias que ele não possui.
- A suíte de integração atual usa EF InMemory e metadados Npgsql; não executa PostgreSQL nem migrations reais. Os novos testes relacionais precisam ser executados de fato para demonstrar as garantias transacionais propostas.
- Os números de limite de arquivo, resposta, linhas e timeout de banco são parâmetros técnicos iniciais propostos para a implementação, configuráveis; não foram decisões adicionais de produto. Os 60 segundos de preparação e a separação da gravação foram confirmados na conversa.
- A API gratuita foi escolhida ciente das condições de tratamento de dados: o provedor pode usar entrada e saída para melhoria de produtos e revisão humana. Não persistir a imagem no bot não elimina o processamento/retenção do provedor. [Termos Gemini](https://ai.google.dev/gemini-api/terms).
- As fontes oficiais consultadas sustentam a modalidade gratuita e o catálogo atual, mas não demonstram acurácia nas notas deste usuário nem garantem cotas. [Modelos](https://ai.google.dev/gemini-api/docs/models), [preços](https://ai.google.dev/gemini-api/docs/pricing). A compatibilidade prática e a disponibilidade dos quatro modelos devem ser verificadas na conta antes da liberação.
- O envio inline e o schema JSON são capacidades documentadas; schema não elimina erro semântico. [Entrada de imagem](https://ai.google.dev/gemini-api/docs/image-understanding), [saída estruturada](https://ai.google.dev/gemini-api/docs/structured-output).
- Reenviar a nota inteira após sucesso parcial pode duplicar registros; ausência de resposta exige consulta pelo `/listar`. Se a confirmação do banco se perder, a aplicação deve admitir a incerteza. Essas limitações são parte do escopo aceito, não pendências de uma fila futura obrigatória.
- A entrega deve ser dividida em tickets verticais com comportamento observável, critérios de aceite e dependências reais. Escrever/publicar a spec e os tickets não inicia a implementação nem altera a versão em produção.
