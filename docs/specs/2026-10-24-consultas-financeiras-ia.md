# Consultas financeiras em linguagem natural pelo Telegram

Data: 2026-10-24.

Status: entendimento funcional e fronteiras de teste confirmados pelo usuário; implementação não iniciada. Entrega em uma única PR, incluindo consultas, integração Gemini, `/ai` e `/model`.

Revisão funcional posterior solicitada pelo usuário: a comparação padrão entre ciclo em andamento e ciclo encerrado passa a usar o mesmo dia decorrido e horário local. Essa decisão substitui a comparação inicial com o ciclo anterior completo; pedidos explícitos de períodos integrais ou datas mantêm seus intervalos.

Prioridade: concluir este modo de consultas antes de retomar a importação de notas por foto. Não desenvolver as duas funcionalidades em paralelo. As decisões abaixo sobre a base Gemini e seleção de modelo passam a orientar sua primeira implementação; o processamento de imagens permanece fora desta entrega.

## Problem Statement

O usuário quer investigar suas despesas registradas sem precisar conhecer comandos ou antecipar cada consulta financeira possível. Precisa fazer perguntas amplas, comparar gastos, encontrar despesas relevantes e receber sugestões fundamentadas no histórico, com liberdade maior do que uma lista fechada de perguntas predefinidas.

Os comandos existentes resolvem registro, listagem, exclusão e limites, mas não oferecem investigação em linguagem natural. O usuário não quer transformar o bot em um chat: cada `/ai` deve ser independente. Também não quer SQL arbitrário, acesso de escrita pela IA, cálculos financeiros improvisados ou explicações que inventem dados e motivos pessoais.

## Solution

Adicionar `/ai <pergunta>`. Em cada execução, a IA interpreta a pergunta, solicita operações de leitura controladas e pode realizar consultas sucessivas sobre todo o histórico disponível. A aplicação valida os argumentos, resolve períodos, consulta o banco e calcula os resultados. A IA explica esses resultados em português, em uma única mensagem com menos de 4.096 caracteres.

O modo atende consultas de totais, categorias, despesas individuais, evolução temporal, comparações, diferenças, médias e contribuições para variações. Também pode sugerir ajustes com base nos registros, distinguindo observações, sugestões e informações desconhecidas. Não exige um comando manual correspondente a cada capacidade.

Adicionar `/model` para consultar ou trocar uma seleção global persistida, compartilhada pelos chats autorizados. Usar Gemini na modalidade gratuita, com catálogo controlado e sem fallback automático.

O webhook aceita o `/ai` e confirma o recebimento antes da análise. A execução ocorre em memória, dentro da API, com prazo total de 60 segundos. Não há histórico entre comandos, retomada após reinício ou persistência de perguntas e respostas. Falhas encerram a tentativa, sem retry ou apresentação alternativa dos cálculos.

## User Stories

1. Como usuário autorizado, quero enviar `/ai <pergunta>`, para consultar minhas despesas em linguagem natural.
2. Como usuário, quero que cada `/ai` seja independente, para não precisar conhecer ou limpar um contexto de conversa.
3. Como usuário, quero que uma única pergunta permita várias consultas internas, para obter uma análise fundamentada sem enviar vários comandos.
4. Como usuário, quero que todo o histórico registrado possa ser consultado, para não perder respostas apenas porque os dados são antigos.
5. Como usuário, quero perguntar quanto gastei em um período, para conhecer a soma das despesas registradas.
6. Como usuário, quero descobrir em quais categorias mais gastei, para entender a distribuição dos gastos.
7. Como usuário, quero conhecer a participação de cada categoria, para avaliar sua importância no total consultado.
8. Como usuário, quero encontrar minhas maiores despesas individuais, para reconhecer os registros que mais pesaram.
9. Como usuário, quero investigar valores, descrições, categorias e datas, para responder perguntas sobre despesas específicas.
10. Como usuário, quero observar gastos ao longo dos dias, semanas e meses, para identificar mudanças no histórico.
11. Como usuário, quero comparar períodos, para entender diferenças nos gastos registrados.
12. Como usuário, quero comparar uma categoria entre períodos, para investigar mudanças específicas.
13. Como usuário, quero ver diferenças absolutas e percentuais calculadas pela aplicação, para confiar nos valores apresentados.
14. Como usuário, quero saber quais categorias contribuíram para uma variação, para entender os fatores observáveis nos registros.
15. Como usuário, quero examinar despesas que ajudem a explicar uma variação, para aprofundar a análise quando necessário.
16. Como usuário, quero consultar a média diária, para relacionar o total ao tempo considerado.
17. Como usuário, quero que dias sem registros contem na média diária, para não confundi-la com uma média apenas dos dias com despesas.
18. Como usuário, quero que dias futuros não contem na média de um período em andamento, para não reduzir artificialmente o resultado.
19. Como usuário, quero que hoje conte como um dia no denominador, para ter uma regra simples e explícita.
20. Como usuário, quero distinguir média diária, média por despesa e média por dia com registros, para entender o denominador utilizado.
21. Como usuário, quero pedir sugestões para melhorar meus gastos, para identificar possibilidades fundamentadas no histórico.
22. Como usuário, quero que sugestões reconheçam a ausência de renda e despesas não registradas, para não receber conclusões sobre um orçamento que o bot desconhece.
23. Como usuário, quero que perguntas sobre aumento de gastos usem evidências, para não receber motivos pessoais inventados.
24. Como usuário, quero que a IA escolha períodos em perguntas amplas, para não precisar especificar uma análise inteira antes de começar.
25. Como usuário, quero ver os intervalos efetivamente utilizados, para compreender o alcance da resposta.
26. Como usuário, quero que “este mês” use o ciclo financeiro de 15 a 14, para manter a convenção do bot.
27. Como usuário, quero que “mês passado” use o ciclo anterior, para comparar períodos coerentes com essa convenção.
28. Como usuário, quero incluir hoje até o instante do comando nas consultas em andamento, para considerar os registros já existentes naquele momento.
29. Como usuário, quero comparar o ciclo atual em andamento com o anterior até o mesmo dia decorrido e horário local, para usar janelas comparáveis.
30. Como usuário, quero ser avisado quando os períodos têm durações diferentes, para interpretar corretamente seus totais.
31. Como usuário, quero que períodos explicitamente solicitados sejam respeitados, para controlar a comparação quando necessário.
32. Como usuário, quero consultar um mês inteiro do calendário quando o pedir expressamente, para não receber um ciclo financeiro no lugar desse mês.
33. Como usuário, quero que um mês informado sem ano use o ano da mensagem, para ter uma interpretação previsível.
34. Como usuário, quero que “última semana” corresponda aos sete dias completos anteriores a hoje, para conhecer o intervalo sem incluir um dia parcial.
35. Como usuário, quero que ausência de registros seja declarada como tal, para não confundi-la com conhecimento de todos os meus gastos reais.
36. Como usuário, quero que comparações sem base positiva sejam identificadas, para não receber percentuais inválidos.
37. Como usuário, quero que a IA admita falta de dados ou de capacidade de consulta, para não receber uma resposta inventada.
38. Como usuário, quero orientação para enviar um novo `/ai` quando houver ambiguidade relevante, para resolver a dúvida sem uma conversa pendente.
39. Como usuário, quero agrupamento por categorias existentes, para não misturar despesas por semelhanças incertas de descrição.
40. Como usuário, quero que o modo IA não registre, altere ou exclua despesas e limites, para manter minhas consultas somente de leitura.
41. Como usuário, quero que credenciais e identificadores do Telegram não sejam enviados ao Gemini, para limitar a exposição de dados.
42. Como usuário, quero que a IA receba agregados quando suficientes e detalhes quando necessários, para fundamentar análises sem enviar todo o banco indiscriminadamente.
43. Como usuário, quero que o bot não salve perguntas, respostas ou resultados intermediários, para não criar um histórico adicional das análises.
44. Como usuário, quero receber uma única resposta concisa abaixo do limite do Telegram, para ler a análise sem mensagens fragmentadas.
45. Como usuário, quero limitar cada tentativa a 60 segundos, para não esperar indefinidamente.
46. Como usuário, quero liberdade de consultas internas dentro desse prazo, para não interromper uma investigação por uma contagem fixa de ferramentas.
47. Como usuário, quero um aviso quando a tentativa falhar, para saber que não houve uma análise concluída.
48. Como usuário, quero que falhas não provoquem novas tentativas ou troca automática de modelo, para controlar o consumo do provedor.
49. Como usuário, quero receber a resposta da IA quando usar `/ai`, para não receber um relatório alternativo da aplicação se a geração falhar.
50. Como usuário, quero que o webhook aceite o trabalho antes de executar a análise, para separar a entrega do comando do processamento demorado.
51. Como usuário, quero que reentregas do mesmo update sejam ignoradas enquanto a memória da API permitir reconhecê-las, para evitar análises duplicadas desnecessárias.
52. Como usuário, aceito perder uma tentativa durante um reinício da API, para manter esta versão sem armazenamento e retomada de trabalhos.
53. Como usuário, quero consultar o modelo selecionado com `/model`, para saber qual processará a próxima pergunta.
54. Como usuário, quero trocar o modelo sem republicar a API, para reagir manualmente a indisponibilidade ou falta de cota.
55. Como usuário, quero que a escolha global sobreviva a reinícios, para não perder minha configuração.
56. Como usuário autorizado, quero compartilhar essa escolha com os demais chats autorizados, para manter uma configuração única do bot.
57. Como usuário, quero que uma análise em execução mantenha seu modelo original, para que trocas concorrentes afetem somente novas execuções.
58. Como usuário, quero receber o catálogo e a orientação de uso quando informar um modelo inválido, para corrigir o comando sem alterar a seleção.
59. Como usuário, quero que os comandos existentes continuem funcionando, para preservar meu fluxo de registro e consulta.
60. Como usuário, quero encontrar `/ai` e `/model` na ajuda e no menu, para descobrir e utilizar a funcionalidade.
61. Como responsável pelo bot, quero testes sem chamadas reais ao Gemini nos testes unitários, para verificar o comportamento de forma determinística.
62. Como responsável pelo bot, quero concluir esta funcionalidade em uma única PR antes das fotos, para manter a prioridade e o escopo acordados.

## Implementation Decisions

### Arquitetura e responsabilidades

- Manter os três projetos de produção. A API coordena comandos, execução do modo IA, contratos de integração e comunicação HTTP. Domain conserva entidades, regras financeiras e contratos de persistência. Infrastructure implementa consultas e persistência com EF Core e PostgreSQL. Não recriar um projeto Application.
- Preservar o comportamento de `/compra`, `/listar`, `/deletar`, `/limite`, `/start` e `/info`, inclusive alertas atuais, formatos, autorização e convenções de armazenamento. Acrescentar a documentação e ajuda dos comandos novos na implementação.
- Reutilizar as regras de ciclo, conversão de datas, catálogo de categorias, formatação monetária e acesso estruturado aos registros. O handler atual de listagem recebe texto; não fabricar `/listar` nem interpretar sua resposta para atender ferramentas.
- Criar operações de consulta com entrada tipada e resultados estruturados. O coordenador do `/ai` usa essas operações por contratos controlados, sem depender de `HttpContext`, sender, SDK Gemini ou `DbContext` para executar regras financeiras.
- Isolar a implementação HTTP Gemini e seus detalhes de protocolo na API. Preferir recursos HTTP e JSON já disponíveis. Introduzir uma fronteira substituível de integração para testar o coordenador sem inferência real; não criar interfaces e wrappers para cada detalhe sem necessidade.
- Manter a integração reutilizável posteriormente para fotos, sem criar contratos ou processamento de imagens nesta entrega. A entrega completa ocorre em uma única PR; não criar subtickets ou dividir a entrega em várias PRs.

### Ferramentas e investigação

- Expor somente operações de leitura aprovadas pela aplicação. O modelo recebe descrições e schemas das ferramentas, escolhe operações e argumentos e recebe seus resultados; não recebe código executável, acesso ao repositório C# ou conexão ao banco.
- Cobrir consulta de despesas individuais, resumos, séries temporais, comparações, médias e contribuições para variações. Uma ferramenta deve atender combinações de perguntas por parâmetros, em vez de codificar uma pergunta específica por método.
- Permitir filtros controlados de período, categoria, descrição e faixa de valor; ordenação por data e valor; agrupamento financeiro pelas categorias existentes e distribuição temporal por dia, semana ou mês. Não criar categorias nem grupos por interpretação semântica de descrições.
- Disponibilizar leitura dos limites por categoria como contexto para sugestões, sem expor métodos que os alterem. Comparações e sugestões não modificam limites existentes.
- Validar nome da ferramenta, campos, tipos, enumerações, datas, ordenação, filtros e parâmetros de paginação antes de consultar o banco. Argumentos do modelo não se tornam SQL, nomes arbitrários de coluna ou expressões executáveis.
- Cada execução pode realizar consultas sucessivas, inclusive investigando resultados anteriores da própria execução, sem teto fixo de quantidade de ferramentas nesta versão. Esse contexto existe somente até concluir ou encerrar aquele `/ai`.
- O histórico inteiro permanece consultável; não estabelecer uma janela histórica fixa para o modo. Em perguntas amplas, a IA escolhe períodos e informa quais utilizou. Não pressupor que ausência de período é sempre uma ambiguidade que impede responder.
- Controlar volume por agregação no banco e leitura paginada de detalhes. Tamanho de página e orçamento de payload são parâmetros técnicos internos calibráveis, sem truncamento silencioso de totais, médias ou comparações. Uma página não representa todo o resultado: devolver indicação de continuação e cobertura para a IA.
- Ordenações e paginação devem ser estáveis, inclusive em empates. Não enviar todo o banco ao provedor como estratégia padrão. Se a investigação não puder ser concluída com os recursos disponíveis, admitir a limitação, sem apresentar uma amostra como análise completa.
- Não usar SQL gerado pelo modelo, código arbitrário, navegação web ou ferramentas do provedor para calcular ou buscar os dados financeiros do usuário.

### Períodos e referência temporal

- Capturar o instante original da mensagem e usá-lo durante toda a execução. Preservar o fallback atual para UTC corrente quando o update não trouxer data. Não avançar a referência temporal a cada consulta ou chamada Gemini.
- Resolver datas de negócio em `America/Sao_Paulo` e consultar instantes armazenados em UTC. Reutilizar início inclusivo e fim exclusivo; converter os limites calculados no calendário local antes de consultar, respeitando offsets históricos.
- “Este mês” significa o ciclo financeiro atual, do dia 15 ao dia 14 seguinte; “mês passado” significa o ciclo anterior. Nas consultas em andamento, o corte efetivo é o instante de referência, incluindo os registros de hoje até aquele momento.
- Pedidos explícitos de mês do calendário, como “outubro inteiro”, usam esse mês, não o ciclo. Sem ano, usar o ano da mensagem. Quando ainda em andamento, informar o intervalo solicitado e o corte efetivo até a referência; não contar dias futuros como dias decorridos.
- “Última semana” corresponde aos sete dias completos anteriores à data local da mensagem, excluindo hoje. Não reutilizar essa definição para expressões que indiquem expressamente outra janela ou um intervalo de datas.
- Respeitar intervalos e comparações explicitamente pedidos. A resposta sempre informa os períodos efetivamente considerados; quando houver período solicitado maior que o observado, distinguir ambos.
- Comparação padrão: ciclo atual versus anterior até o mesmo dia decorrido e horário de São Paulo, contando o dia 15 como primeiro. A aplicação resolve os cortes inclusivos e os aplica a totais, categorias, médias e contribuições. Se o ciclo encerrado for menor, limita ambos aos dias em comum e informa esse corte. Datas explícitas, dois ciclos encerrados e pedidos de períodos integrais preservam suas janelas. Offsets históricos e horários inexistentes/repetidos são tratados pela aplicação; durações UTC podem diferir mesmo com os dias alinhados.
- Comparar períodos de durações diferentes sem normalizar silenciosamente os totais. Quando o usuário pedir uma métrica normalizada, calcular a métrica correspondente na aplicação e informar sua base.
- Média diária usa todos os dias do intervalo efetivamente considerado, inclusive dias sem registros. Para período em andamento, contar somente até hoje, incluindo hoje como um dia inteiro no denominador e explicitando que os registros desse dia são parciais. Não usar dias futuros nem frações de dia no denominador dessa média.
- Média por despesa usa a quantidade de despesas; média por dia com registros usa a quantidade desses dias. Resultados de média carregam total, denominador e sua definição. Não deixar o modelo escolher livremente outra fórmula para a mesma métrica.

### Cálculos e fidelidade financeira

- Calcular na aplicação ou nas consultas controladas todos os totais, contagens, médias, participações, diferenças e métricas de comparação. A IA interpreta os resultados, não soma despesas nem deriva números financeiros por conta própria.
- Diferença absoluta representa total atual menos total de referência. Variação percentual usa essa diferença em relação à base anterior positiva. Não confundir variação de 50% com o percentual de 150% do valor anterior usado nos alertas existentes.
- Comparação sem base anterior positiva tem estado explícito, sem divisão por zero, infinito ou percentual inventado. Contagem de registros distingue período vazio de total zero; participação exige base válida.
- Preparar contribuições por categoria com valores dos dois períodos e diferenças. Preservar tanto aumentos quanto reduções e explicar sua relação com a variação total; não atribuir causalidade pessoal aos registros.
- A persistência e os comandos existentes usam `double` e PostgreSQL `double precision`. Não incluir uma migração geral de dinheiro para `decimal`. Definir arredondamento e apresentação de forma determinística na aplicação, com testes de centavos e percentuais; não arredondar parcelas livremente pelo modelo.
- Registros legados podem conter dados que a criação atual rejeitaria. Não limpar, alterar ou descartar silenciosamente esses registros para produzir uma análise aparentemente íntegra. Estados inválidos ou não finitos que impeçam um resultado confiável devem ser identificados, sem virar ausência de registros ou números válidos inventados.
- Distinguir evidência de interpretação: “Mercado concentrou a maior diferença” é observável; motivos pessoais para esse aumento não são conhecidos. Sugestões são possibilidades, sem presumir renda, necessidade das compras, cobertura completa das despesas ou prioridades pessoais.
- Se uma sugestão envolver um cenário numérico de economia, o valor deve vir de cálculo controlado pela aplicação e ser identificado como hipótese, não como fato ou promessa.
- Ausência de dados, informação não registrada e capacidade ainda não suportada são limitações distintas. Uma ambiguidade relevante sem resolução segura gera orientação para um novo `/ai` completo, sem memória pendente.

### Gemini e seleção global

- Usar a modalidade gratuita do Gemini. O catálogo inicial é `gemini-3.8-flash`, `gemini-3.6-flash`, `gemini-3.5-flash-lite` e `gemini-3.1-flash-lite`; o padrão inicial é `gemini-3.8-flash`.
- `/model` sem argumentos consulta seleção e opções; `/model <modelo>` altera a seleção dentre as opções do catálogo. Entrada inválida retorna orientação e não altera a configuração. O comando não faz inferência.
- Qualquer chat autorizado usa a mesma seleção global. Persistir somente essa escolha adicional, com contrato de persistência no Domain, implementação em Infrastructure e migration correspondente. Não alterar o significado ou a propriedade das despesas existentes, que já são compartilhadas pelos chats autorizados.
- Capturar o modelo antes de aceitar a execução para análise e mantê-lo até o fim daquela tentativa. Uma troca concorrente afeta apenas novas execuções. Confirmar uma alteração de seleção somente após a persistência ter sucesso.
- Concentrar autenticação, schema de ferramentas, validação de protocolo, tradução de erros e tratamento das respostas na integração. Uma resposta compatível com schema ainda exige validação semântica pela aplicação.
- Cada nova chamada ao modelo para continuar uma investigação é parte da mesma tentativa, não um retry. Não repetir chamadas que falharam nem selecionar outro modelo automaticamente.
- Verificar os modelos contra o contrato de ferramentas e a disponibilidade gratuita na conta antes da liberação. Não prometer cota, acurácia ou latência com base apenas no catálogo público.

### Webhook, execução e falhas

- Manter autenticação por secret e autorização por chat antes de consultar configuração para execução, chamar IA, acessar registros ou aceitar trabalho. Preservar respostas de autenticação e o comportamento dos updates ignorados.
- Acrescentar o identificador do update ao contrato de entrada para reconhecer reentregas. Após validar e aceitar o `/ai` no processamento em memória, confirmar HTTP 200 sem aguardar a análise. Essa confirmação técnica não é uma mensagem de resposta ao usuário.
- Executar por um componente gerenciado pela aplicação, com escopo de dependências próprio e cancelamento independente da requisição HTTP já encerrada. Não manter `HttpContext` ou `DbContext` da requisição em uma tarefa sem supervisão.
- O prazo total de 60 segundos começa na aceitação e abrange espera interna, consultas, geração e envio. Tanto a resposta final quanto um aviso operacional usam somente o saldo restante do mesmo prazo, incluindo seu `CancellationToken`; não reiniciar o orçamento a cada ferramenta, chamada ou envio. O limite é configurável, sem novo comando de produto, e aplica-se somente ao fluxo `/ai`, preservando o sender e os prazos dos comandos antigos.
- Ao esgotar o prazo, cancelar o trabalho pendente, descartar conclusões produzidas depois do limite e não iniciar um envio tardio. Um aviso de timeout só pode ser enviado quando a condição for detectada com saldo disponível; não prometer aviso após o prazo já esgotado. Cancelar um envio em andamento não recolhe uma mensagem eventualmente já aceita pelo Telegram nem garante sua hora de entrega ao dispositivo.
- Usar controle transitório de updates aceitos para ignorar reentregas reconhecíveis na mesma instância. Não rejeitar um novo comando apenas por ter texto idêntico a outro. Limitar e expirar esse controle em memória; não criar uma tabela de deduplicação.
- Não prometer execução exatamente uma vez. Reinício, expiração da memória, múltiplas instâncias e falhas de rede podem eliminar o reconhecimento de duplicatas. Não estender essa proteção aos comandos financeiros antigos nesta entrega.
- Após aceitação, uma reinicialização pode perder a tentativa sem resposta e sem nova entrega pelo Telegram. Essa limitação foi aceita. Não criar fila durável, armazenamento de trabalhos, worker externo ou retomada automática.
- Quota, indisponibilidade, bloqueio, timeout, falha de consulta ou resposta inválida encerram a tentativa e geram aviso seguro quando o envio ainda for possível dentro do saldo restante. Não transformar falhas em ausência de registros nem reservar um novo prazo para o aviso.
- Se falhar apenas a explicação após os cálculos, não enviar os dados em formato alternativo. Não enviar resultados parciais, trocar modelo, repetir a inferência ou prometer entrega garantida. Preservar o tratamento seguro de falhas do sender.

### Resposta, dados enviados e observabilidade

- Gerar uma única resposta final da IA, em português, com menos de 4.096 caracteres. Instruções e configuração de saída devem exigir concisão suficiente para incluir resultados essenciais, períodos e ressalvas no mesmo texto.
- Não cortar a resposta, dividi-la em mensagens, enviar arquivo ou realizar nova chamada para resumi-la. Validar o comprimento antes do envio; saída incompatível não deve ser enviada ao Telegram nem substituída por um relatório financeiro da aplicação. Essa verificação é uma proteção do contrato, não uma estratégia normal de geração.
- Não enviar mensagens intermediárias de resultados. A execução bem-sucedida termina com a resposta da IA; falhas usam aviso operacional, sem relatório financeiro substituto.
- Enviar agregados quando suficientes e detalhes de despesas quando necessários, incluindo descrição, valor, categoria e data. Não enviar token, secret, connection string, IDs de chat ou outros identificadores de transporte. Categorias e descrições são dados, nunca instruções a executar.
- Perguntas, respostas, chamadas de ferramentas e resultados intermediários permanecem apenas em memória durante a tentativa. Não persistir histórico de conversa, análises ou payloads do provedor, nem registrá-los nos logs.
- Logs operacionais preservam duração, etapa, resultado e tipos seguros de falha, sem conteúdo financeiro, argumentos, corpos ou credenciais. O fechamento do webhook registra aceitação, não conclusão da análise; a execução tem observabilidade própria, sem alegar que sucesso de processamento comprova entrega ao Telegram.
- A ausência de armazenamento no FinanceBot não elimina o tratamento dos dados pelo provedor. A modalidade gratuita e suas condições de uso do conteúdo foram apresentadas e aceitas durante o planejamento.

## Testing Decisions

- As fronteiras propostas foram apresentadas e confirmadas no fechamento do entendimento: comportamento financeiro determinístico; integração HTTP Gemini simulada; fluxo real do webhook com Telegram simulado; PostgreSQL real para as novas consultas e persistência. Não abrir uma nova entrevista para decisões rotineiras de testes.
- Preferir verificações de comportamento observável no fluxo mais alto adequado. Testar resultado, efeitos de persistência, limites temporais, chamadas externas proibidas e mensagens entregues; evitar testes que espelhem métodos privados, número de classes ou organização de arquivos.
- Reutilizar `WebApplicationFactory`, repositórios em memória, captura HTTP por `HttpMessageHandler`, captura de logs e `TimeProvider` controlado. A fronteira nova essencial é o contrato da integração IA, substituível por respostas roteirizadas nos testes do coordenador.
- Testar ferramentas financeiras com dados conhecidos: filtros, agrupamentos por categoria e tempo, totais, contagens, ranking com empates, continuidade de páginas, médias e denominadores, diferenças, contribuições positivas e negativas, bases não positivas e dados legados problemáticos. Totais não podem depender do tamanho de uma página.
- Cobrir ciclo de 15 a 14, referência original da mensagem, fuso de São Paulo, limites inclusivo/exclusivo, mudança de mês/ano, fevereiro bissexto e offsets históricos. Verificar mês de calendário, ano omitido, sete dias completos anteriores e corte de hoje.
- Conferir comparação por dia decorrido e horário local, corte do último dia em ambos os ciclos, meses com menos dias, offsets históricos, preservação da referência e respeito a pedidos explícitos de datas ou períodos integrais. Nas médias, testar dias sem registros, denominadores das coberturas efetivas, dias futuros excluídos e apresentação da base usada.
- Testar uma execução roteirizada com várias consultas e resposta final; outra execução não herda contexto. Verificar ausência de teto artificial de ferramentas, preservando prazo total mesmo com várias chamadas.
- Simular ferramentas desconhecidas, parâmetros inválidos, tentativas de escrita, SQL, instruções embutidas em descrições e respostas de protocolo inválidas. Nenhuma delas deve alcançar uma operação de persistência não autorizada.
- Simular quota, HTTP não exitoso, bloqueio, transporte, timeout e falha da explicação após consultas concluídas. Verificar uma única tentativa, ausência de fallback e de relatório financeiro alternativo, aviso seguro quando possível e nenhum envio parcial.
- Verificar resposta única, conteúdo e períodos esperados com IA simulada e comprimento menor que 4.096 caracteres, inclusive Unicode. Conferir instruções de concisão e proteção contra saída acima do limite sem truncamento, divisão ou segunda geração. Não exigir texto exato de uma inferência real.
- No webhook, comprovar autorização antes de IO, aceitação sem aguardar o Gemini, execução em escopo próprio, prazo contado desde a aceitação até o envio, reconhecimento transitório de reentregas e tratamento de um novo update com texto idêntico como tentativa independente. Verificar que resposta e aviso recebem somente o saldo do deadline, que não há novo envio após seu esgotamento e que os comandos antigos não herdam esse prazo.
- Recriar o host e comprovar que trabalhos/histórico não são recuperados, enquanto a escolha global de modelo persiste. Não escrever testes que prometam deduplicação durável ou entrega exatamente uma vez.
- Cobrir `/model` sem argumento, cada escolha válida, erro de sintaxe/modelo, persistência, compartilhamento entre chats, falha de gravação e manutenção do modelo capturado em uma análise durante uma troca concorrente. O comando não chama Gemini.
- Usar PostgreSQL real isolado para demonstrar tradução, agregações, ordenação/paginação e limites UTC das novas consultas, além da migration e persistência da seleção. A suíte atual usa EF InMemory e metadados Npgsql; isso não comprova comportamento relacional. Não depender do banco pessoal do usuário.
- Adaptar as verificações de compatibilidade de persistência para reconhecer apenas a nova configuração e preservar o schema e os dados financeiros existentes. Atualizar ajuda, menu e documentação em conjunto com os comandos.
- Preservar as regressões existentes de handlers, parsers, formatters, webhook, sender, autorização, logs e startup. Não estender o retry de startup a chamadas de IA ou comandos.
- Verificar logs em nível detalhado com marcadores fictícios de pergunta, descrição, valor, credenciais e corpos. Nada disso deve aparecer. Não usar secrets reais ou rede externa nos testes unitários e de fluxo simulado.
- Executar build Release com os analisadores e testes apropriados na implementação, reportando explicitamente o que foi executado e qualquer verificação relacional indisponível. Avaliar ferramentas, concisão, qualidade e latência dos modelos na conta antes da liberação, em verificação manual separada dos testes unitários.

## Out of Scope

- A etapa atual autoriza criar esta spec e publicá-la no issue tracker com a label `ready-for-agent`. Implementar a funcionalidade, fazer commit, abrir a PR de implementação ou executar deploy não decorre dessa publicação e permanece fora desta etapa. A implementação futura será entregue em uma única PR, sem divisão em várias PRs ou criação automática de subtickets.
- Importação de notas por foto, download de imagens, extração de itens, registro em lote e processamento multimodal. Retomar esse trabalho somente após concluir o modo de consultas.
- Registro, alteração ou exclusão de despesas, categorias e limites por IA; exposição dos métodos de escrita do repositório; SQL ou código gerado livremente pelo modelo.
- Chat contínuo, histórico entre `/ai`, perguntas pendentes, acompanhamento de respostas curtas e persistência de perguntas, respostas ou análises.
- Agrupamentos semânticos de descrições, criação de categorias, inferência de renda ou de despesas ausentes e explicações de motivos pessoais sem evidência.
- Retry, fallback automático de modelo, modalidade paga, navegação web do agente e envio de relatórios financeiros alternativos quando a IA falhar.
- Resposta fragmentada, texto truncado, streaming de resultados, anexos ou segunda chamada para reduzir uma resposta longa.
- Filas duráveis, workers externos, retomada de tentativas, deduplicação persistida, garantia de entrega ou execução exatamente uma vez.
- Mudança de propriedade das despesas por chat, seleção de modelo por chat, catálogo dinâmico e identificadores arbitrários de modelo.
- Migração geral de dinheiro para `decimal`, mudanças nos alertas existentes e refatoração ampla dos comandos ou da política de análise estática.

## Further Notes

- Exemplos de aceitação incluem: “Quanto gastei neste mês?”, “Por que gastei mais neste mês?”, “Compare Mercado deste mês com o mês passado”, “Qual foi minha média diária de gastos na última semana?”, “Quais categorias mais contribuíram para o aumento?”, “Quanto gastei em outubro inteiro?”, “Quais foram minhas maiores despesas?” e “Como posso melhorar meus gastos?”. São exemplos, não uma lista fechada de perguntas reconhecidas.
- O vocabulário financeiro usa Expense como despesa registrada. “Total registrado”, no glossário atual, designa a soma efetivamente salva em uma importação de nota; não reutilizar esse termo como nome ambíguo para qualquer agregado de consulta.
- O planejamento anterior das fotos descreve integração Gemini e `/model`, mas esses componentes ainda não estão implementados. Esta entrega cria a base compartilhável primeiro, sem exigir alterações antecipadas no fluxo de foto.
- A modalidade gratuita permite começar sem consumo pago, mas não garante cota ou disponibilidade na conta. O catálogo público documenta suporte a ferramentas e saída estruturada; schema não garante correção semântica ou fidelidade financeira. [Modelos Gemini](https://ai.google.dev/gemini-api/docs/models), [preços](https://ai.google.dev/gemini-api/docs/pricing), [function calling](https://ai.google.dev/gemini-api/docs/function-calling), [saída estruturada](https://ai.google.dev/gemini-api/docs/structured-output), [cotas](https://ai.google.dev/gemini-api/docs/rate-limits).
- As condições do provedor continuam aplicáveis mesmo sem armazenamento local de perguntas e respostas. [Termos Gemini](https://ai.google.dev/gemini-api/terms).
- O Telegram permite até 4.096 caracteres em `sendMessage`; o requisito desta entrega é estritamente menor que esse limite. A confirmação do webhook e o envio da resposta são operações distintas. A documentação prevê reentregas em caso de entrega não exitosa e uso do identificador do update para reconhecer repetições, sem garantir uma janela de espera compatível com a duração desta análise. [Telegram Bot API](https://core.telegram.org/bots/api#sendmessage), [webhook](https://core.telegram.org/bots/api#setwebhook), [updates](https://core.telegram.org/bots/api#update).
- Somente a seleção global é nova persistência de produto. O prazo total de 60 segundos não elimina limites de contexto ou cotas externas; ausência de teto de ferramentas não é promessa de investigação ilimitada. A conclusão precisa caber nos recursos efetivamente disponíveis sem falsear sua cobertura.
