# Lições do CI — leia antes de entregar (Chefe CDML, 27/11/2026)

Pedido do dono (27/11): "Estamos tendo muitas falhas ultimamente... coloque nos md para que aprendam e evitem os erros."
Cada item abaixo já derrubou uma rodada (v79–v85). Quem entrega confere a lista ANTES da linha em `prontos.md`.

## 1. O robô não pode depender do dia nem da hora
Falhou: semana sem grade numa sexta (só sobravam 9 livres), pedido pelo portal à noite (dia sem vaga), retorno sugerido num dia
sem a profissional, semente de pacote num dia em que a doutora não atende.
- Nunca supor "hoje tem horário livre". Se precisar de vaga, ande para o próximo dia/semana com vaga (até 7 tentativas).
- Semente com data RELATIVA a hoje e profissional que atende todo dia útil; nada de "a Dra. X, que só atende seg/qua/sex".
- Antes de entregar um robô de agenda, rode-o pensando em: sexta à tarde, sábado, domingo, 23h, feriado.

## 2. Espere o estado, nunca o tempo
Falhou: Esc antes de o foco chegar à janela, lista de horários lida antes de reler o dia novo, × clicado durante a animação,
anel do trilho clicado antes de a Agenda limpar o `?acao=`, campo de arquivo recriado.
- Sempre `Expect(...)` no elemento/atributo que prova que a tela assentou (com Timeout 15 s); nunca `WaitForTimeout` fixo.
- Ação que a tela pode perder (fechar pop-out, escolher arquivo, clicar aba): use o ajudante com nova tentativa (Ajuda.EscolherAsync,
  Ajuda.AbaAsync, FecharDetalheAsync) e, se não existir, crie um com até 3 tentativas.
- O CI é 2–3× mais lento que a máquina. "Passou aqui" não prova nada sobre corrida.

## 3. Mudou a tela? Mude os robôs no MESMO commit
Falhou: `#aba-a-chegar` (abas saíram), título "Produção por profissional" (virou duas tabelas), `[data-inserir-campo]` (saiu),
"Caixa" virou "Entradas e saídas", texto da definição do ticket.
- Antes do commit: `grep -rn "<seletor ou texto que você mudou>" tests/` e ajuste tudo que achar.
- Robô procura por `data-*` estável, não por texto visível. Ao criar elemento novo, ponha um `data-*` para o robô.
- Quem tira algo da tela avisa o Qualidade na mesma mensagem da entrega, com a lista de seletores que saíram.

## 4. Regra de negócio mudou? O teste à mão muda junto
Falhou: ticket médio (recebido → faturado), recebido (só balcão → toda entrada), frequência (ocupados → ocupados na grade).
- Quem muda a regra atualiza no mesmo commit o teste de banco com o número calculado à mão e o texto das Definições.
- O nome de linha/tabela que o teste usa é contrato: mudou o rótulo, avise o Qualidade.

## 5. Contrato entre camadas: o Id certo
Falhou: a tela mandava o Id do TÍTULO e o serviço esperava o da PARCELA (recibo nunca abria em produção); rota DICOM com Id vazio
(`dicom//miniatura`).
- Todo método que recebe Guid diz no nome do parâmetro de quê ele é (`parcelaId`, não `id`).
- Teste de tela que clica e confere que o serviço recebeu o Id certo (dublê que falha com Id errado).

## 6. Fechar a tela não pode virar erro no log
Falhou: Trilha, TabelaExtrato, FotoPelaWebcam e a revalidação do login gravavam "Unhandled exception in circuit" quando a tela
fechava no meio de uma chamada.
- Todo `DisposeAsync` que chama o navegador: `catch (JSDisconnectedException)`, `catch (OperationCanceledException)` (cobre
  TaskCanceled) e `catch (JSException)`.
- Leitura longa respeita o `CancellationToken` e trata o cancelamento como fim normal.
- Nunca `catch` repetido do mesmo tipo (CS0160 quebrou um push).

## 7. CSS global tem efeito longe
Falhou: o zoom do celular.css reduzia TODO documento a 90% no papel; botão com duas classes ficou com 40 px no toque.
- Regra que mexe em zoom, tamanho de fonte ou `min-height` geral: confira a impressão (page.pdf) e o toque (48 px) em 390/768.
- Documento é provado por page.pdf no Chrome e no Firefox, nunca por captura de tela.

## 8. Limites invisíveis
Falhou (pego antes): o Kestrel recusa corpo > ~28 MB mesmo com o Nginx liberado.
- Upload grande: limite no endpoint (IHttpMaxRequestBodySizeFeature), no Nginx só naquela rota, e disco temporário com folga.

## 9. Dois agentes no mesmo arquivo = conflito
Falhou: recibo corrigido pelo Design e pela Qualidade de jeitos diferentes; prévia do documento corrigida pela Clínica e pelo Design.
- O contrato (CONTRATOS.md) diz quem é dono de cada arquivo. Achou defeito no arquivo de outro? Avise o dono; não corrija junto.
- Se precisar mexer, diga no `prontos.md` qual arquivo e por quê.

## 10. Antes de mandar (todo agente; o Chefe também)
1. `dotnet build CDML.sln -warnaserror` limpo — nunca suba commit que não compila.
   Antes dele, rode `python3 tools/conferir-padroes.py` (segundos; lição 40): o CI roda o mesmo e reprova antes do build.
2. Testes da área com filtro, verdes.
3. `grep` dos seletores/textos que você mudou em `tests/` (item 3).
4. Robô novo ou mexido: roda no CI (regra do dono, 23/11: robôs só no GitHub). Nesta máquina, só UM robô com filtro, e só quando o
   Chefe pedir ou para reproduzir uma falha do CI. Escreva-o pensando em 1366, 390 (e 1920 se for agenda) e no CI lento.
5. Pergunte: depende do dia/hora? (item 1) Espera estado ou tempo? (item 2) Fecha tela limpo? (item 6)
6. Linha em `Shared/CDML/rodada/prontos.md` dizendo o que conferiu desta lista.

## 11. A prévia não é o banco
Falhou: imagens do exame DICOM (coleção filha) não voltavam na prévia; `Dados.Ler<Parcela>()` à parte voltava vazio (RDO com
faturado R$ 0,00, lista de contas sem linha); serviço falso antigo (ContasAReceberDaPrevia) ao lado do motor novo; a semente
usava Adicionar sem SalvarAsync.
- Feature nova na prévia passa pelo MESMO motor e os mesmos dados da tela; nada de serviço falso paralelo.
- Leia as filhas pelo agregado (`t.Parcelas`), não por consulta à parte.
- Semente: `Por(...)`; serviço: Adicionar e depois SalvarAsync. Teste que grava e lê de novo (com a filha).

## 12. Dado de exemplo que esconde o defeito
Falhou: a semente das contas repetia os mesmos 6 valores em todas as abas (contagem errada parecia certa); notas de exemplo com o
CNPJ diferente do da prévia ("não é da clínica").
- Valores diferentes por aba/estado, e um teste que prova que os totais diferem.
- Exemplo e teste usam as constantes da prévia (CNPJ, clínica, profissionais), nunca valor inventado à parte.

## 13. Teste de banco "verde" que nem rodou
Falhou: `[FatoComBanco]` sem o PostgreSQL carregado fica Skipped e o resumo diz "Passed!".
- Antes: `eval "$(bash tools/postgres-local.sh --exportar)"`. Confira "Skipped: 0" nos testes de banco que a entrega cita.

## 14. Arquivo compartilhado de outro agente
Falhou: o CONTRATOS.md da v84 foi reescrito inteiro e a seção do DICOM sumiu.
- Em Shared, só acrescente no fim do arquivo de outro, ou use um arquivo seu por frente. Nunca reescreva.
- Nome novo de record/classe em CDML.Web.Contratos: `grep` antes de criar (colisões já aconteceram).

## 15. O servidor também é parte da entrega
Falhou (pego antes): limite de upload no Nginx, chave nova no cdml.env, pasta nova.
- A entrega que precisa de algo no servidor (Nginx, chave, pasta, limite, serviço) avisa o Servidor CDML na mesma mensagem.
- Chave nova nasce desligada por padrão e só é ligada depois que a versão que a lê está no ar.

## 16. Migração só acrescenta
- Up só com CreateTable/AddColumn/CreateIndex; Drop e Rename só no Down; coluna NOT NULL nova com valor padrão.
- O Servidor confere o Up antes de publicar; se falhar, a rodada para.

## 17. Robô lê o relógio da clínica, nunca o da máquina
Falhou: PedidoPeloPortal, PortalDoPacienteResponsivo, DossieSeisDaRecepcao (DateTime.Today) e RoteiroDoDiaDaClinica (hora real) — o CI
roda em UTC. Use sempre Ajuda.Hoje / Ajuda.Agora. O lote robos-no-relogio (main e "completo") roda agenda/recepção/pacotes/portal em
sexta 17h, domingo 10h e dia útil 23h; falha vira issue.

## 18. Teste novo precisa falhar sem a correção
Desfaça a correção e veja o teste ficar vermelho antes de entregar (prova negativa). Sem isso o teste pode passar à toa.

## 19. Link relativo e console
- Com `<base href>`, o robô usa o `a.href` resolvido pelo navegador, nunca monta a URL à mão (deu 404).
- Erro no console (404, exceção JS) é defeito até provar o contrário: ache a causa, não silencie (pegou `dicom//miniatura`).

## 20. "Cancelled" não é verde
Job cancelado no PR, sem commit novo, = CI incompleto: rode de novo antes de juntar.

## 21. Esperas fixas têm trava
tools/conferir-esperas-fixas.py reprova `WaitForTimeoutAsync` novo sem `// espera-fixa-justificada`; a base (tools/esperas-fixas.json)
só pode descer.

## 22. Tela que lê dado assíncrono não usa `!`
Falhou: a aba Financeiro da ficha fazia `_financeiro!` e quebrava quando era aberta antes de as contas chegarem (NullReference só no CI
lento). Toda leitura que ainda não chegou mostra o "carregando"; `!` em dado de leitura assíncrona é proibido.

## 23. Teste com sorteio cobre todos os sorteios
Falhou: o teste trocava a caixa do 1º caractere da senha sorteada; quando o sorteio começava com número, nada mudava e a senha certa
entrava. Com dado aleatório, prove que a alteração mudou algo (`Should().NotBe(original)`) ou fixe a semente.

## 24. "Instável no CI" pode ser defeito de concorrência de verdade
Falhou: EntradaPeloNavegadorTests (v84 e v86). Não era o teste: o CacheDeAcessos gravava uma releitura VELHA (carimbo antigo) que
terminava depois da troca de senha, e a sessão nova era recusada por até 1 minuto — também em produção, com o servidor carregado.
- Antes de chamar de "instável", procure corrida: tarefa de fundo (Task.Run) que grava estado lido antes de uma mudança.
- Cache com releitura em segundo plano usa versão/contador: só grava se nada mudou durante a leitura.
- Prove com teste determinista (segurar a leitura no meio e mudar o estado), não com repetição.

## 25. Se a "espera a tela assentar" não resolve, o defeito é real
Falhou: o Painel mostrava DUAS ações principais quando a clínica ainda não estava configurada (o "Próximo" do Termine a
configuração). Primeiro tratei como lentidão (v85); na v86 o teste esperou e falhou de novo — era a regra de UI quebrada.
- Componente reaproveitado numa tela com ação principal recebe parâmetro para rebaixar a dele.
- Teste de "uma ação principal só" roda nos dois estados (com e sem o componente opcional).

## 26. Campo de arquivo só recebe a escolha depois de ligado
Falhou: AnexoNaFichaTests na v88 (o PDF não entrou na ficha, sem mensagem; aqui passava). O InputFile do Blazor só ouve o "change"
depois que o JavaScript dele roda (OnAfterRender). O `#fa-arquivo` já estava no DOM antes disso; o arquivo posto nesse intervalo se
perdia — com robô (CI lento) e com pessoa (página pré-renderizada, internet lenta). Esperar mais não era a correção: a tela deixava agir cedo.
- Campo de arquivo usa `CampoDeArquivo` (Design): nasce `disabled` e marca `data-pronto` quando o Blazor o ligou.
- O robô espera `[data-pronto]` antes de `SetInputFilesAsync`; nunca só "attached".
- Prove com teste que segura o "ligar" do JS (bUnit `SetupVoid` sem resultado), não com repetição.

## 27. Toque de 48 vale no tablet também (768 não é celular)
Na v88, os selos-botão da Equipe ganharam 48 px só em `max-width: 767px`. O robô TodasAsTelas no tablet (768 × 1024, toque)
achou alvos de 24 px: 767 deixa o tablet de fora.
- O alvo de toque usa a faixa do projeto: `@media (pointer: coarse), (max-width: 1023px)` (celular.css). Nunca só `767px`.
- Todo elemento clicável novo (selo, pílula, ícone) passa por 390, 768 e 1024 antes de mandar.

## 28. A semente obedece às mesmas regras da tela, em todo dia da semana
Falhou: PedidoPeloPortalTests no CI de sábado, 03h30 (v88). A semente punha o pedido da Helena no "próximo dia útil" sem olhar os
bloqueios; no sábado esse dia era segunda = hoje + 2, o dia do bloqueio "Manutenção do ar-condicionado" (16h–17h), e o pedido caiu às
16h. A recepção clicava "Aceitar", a tela recusava ("Agenda bloqueada") no pop-out e o robô seguia sem ver. Além disso, o robô aceitava
o "último pedido da Helena", que nesse dia era o da semente, não o que ele acabara de fazer.
- Semente que escolhe horário usa a regra de verdade (RegrasDaAgenda.HorariosLivres) com os bloqueios e agendamentos da própria semente.
- Teste da semente roda nos 7 dias da semana (Theory com cada dia), não só no dia em que o CI rodou.
- O robô age sobre o registro que ele criou (dia, hora, profissional, nome com sufixo), nunca por posição (`.First`/`.Last`).
- Depois de uma ação, o robô confere a frase de recusa da tela e falha com ela; não segue em frente como se tivesse gravado.

## 29. Título provisório não é dado: espere o detalhe antes de ler o nome
Na v88, o robô do repasse lia o `h2` do pop-out logo depois de abrir. No CI lento, o título ainda era o provisório "Repasse"
(antes do detalhe chegar), e o robô procurou a linha do profissional "Repasse", que não existe.
- Antes de ler texto de um pop-out que carrega, espere um marcador do dado pronto (aqui `[data-detalhe] [data-regra]`), nunca só o pop-out aberto.
- Tela nova com título provisório: marque o estado pronto (`data-*`) para o robô ter o que esperar.

## 30. Nada de NavigateTo na pré-renderização; o robô espera a tela viva, não o HTML
Na v89, o "Marcar as próximas sessões" do guia recarrega a Agenda com `?acao=proximas` (forceLoad). A Agenda abria o guia e já tirava a
ação do endereço no `OnInitializedAsync`. Na pré-renderização, esse `NavigateTo` vira um redirecionamento para o endereço limpo: a tela
interativa nascia sem a ação e nada abria, nem o aviso. Passou no PR e no domingo-10h só porque, nesses dias, o robô sai antes (a clínica
não atende); na sexta 17h e no dia útil 23h ele chegou lá.
- Ação pelo endereço (`?acao=`): trate no `OnInitializedAsync`, mas limpe o endereço só no `OnAfterRenderAsync` (que não roda na pré-renderização).
- Robô que recarrega a página inteira: o HTML pré-renderizado aparece antes de responder. Espere um sinal da tela viva (aqui, o endereço
  perder o `acao=`) antes de clicar; clique no HTML parado se perde sem erro.
- Calendário (e todo pop-out): conte o que está dentro só depois dele aparecer. Contado antes, o robô via 0, avançava o mês e passava do
  Natal. Ande pelo mês mostrado (o texto), não pela contagem.
- Robô que "sai cedo" em fim de semana não provou o resto: o lote do relógio (sexta 17h, útil 23h) é a única prova do caminho inteiro.

## 31. Fechar o que já está fechando não é falha
Na v89.1, o robô dos documentos A4 apertou Esc e, logo depois, o "fechar tudo" achou o × do mesmo pop-out e clicou nele:
"element was detached from the DOM" e 5 s de espera. O pop-out já tinha fechado com o Esc.
- Laço de "fechar tudo" trata o clique que perde o elemento (Timeout/PlaywrightException) como "já fechou" e confere de novo o que está aberto.
- Não aperte Esc e depois chame o fechar-tudo para a mesma janela: um caminho só.

## 32. Texto escondido para o leitor de tela não é texto sobreposto
Na v90, o robô das mudanças acusou "texto sobreposto" em Entradas e saídas a 390. O texto era o apoio dos indicadores, escondido
no celular com `clip-path: inset(50%)` e caixa de 1 px (lido só pelo leitor de tela). Na captura, nada se cruzava.
- Checagem visual ignora o que a pessoa não vê: `.so-leitor`, `aria-hidden`, e também o recorte de 1 px ou `clip-path` de 50%.
- Antes de corrigir a tela por um achado do robô, olhe a captura: se ela não mostra o defeito, o robô está errado.

## 33. Lista paginada: o item novo pode estar na outra página
Na v90, o robô do preço por exame salvou o preço e procurou a linha só na página 1. A lista tem 10 por página, e a semente do CI
já tinha 12 preços: o novo caiu na página 2.
- Depois de criar, procure a linha com a busca da tela ou andando pelas páginas (`[data-pagina-proxima]`, esperando a contagem mudar).
- Nunca conte só a página 1 de uma lista que cresce com a semente ou com outros robôs.
- (v90, 2ª falha) Antes de pôr a correção num robô, confira o NOME do teste que falhou: o laço entrou no robô vizinho do mesmo arquivo e a falha voltou igual. Um apoio só (`LinhaNaListaAsync`) para todos os robôs que procuram linha nova.

## 34. Código que não mexe na tela não volta ao contexto de quem chamou
Na v90, o `CacheDeAcessosTests` caiu por tempo três vezes: duas na máquina carregada e uma no CI. A lógica do cache estava certa,
mas cada `await` do `CacheDeAcessos` voltava ao contexto de quem chamou. No teste, esse contexto é o do xUnit, que tem poucas linhas
e ficava ocupado com outros testes; na tela, é o circuito do Blazor da pessoa. A leitura terminava no banco e ficava na fila, esperando
o contexto ficar livre, e passava dos 10 s.
- Serviço, cache, porta e repositório (tudo que não desenha tela): `ConfigureAwait(false)` em todo `await`, inclusive no
  `await using` do escopo (`await using var _ = escopo.ConfigureAwait(false);`).
- Prova sem tempo: um `SynchronizationContext` que nunca roda nada (`ContextoOcupado` em `CacheDeAcessosTests`). Sem a correção, o
  teste falha sempre; com ela, passa sempre. Teste que "às vezes" cai por tempo vira um teste que sempre cai.
- No teste de concorrência, espere por sinais (`TaskCompletionSource` a cada leitura concluída), nunca por `Task.Delay` nem por
  laço de consulta.

## 35. Tirar um bloco de CSS: tire as duas chaves
Na v91, ao tirar o CSS da grade, sobrou um `}` solto em recepcao.css. O navegador descartou a regra seguinte (o toque de 48 dos
selos da Equipe) e o robô das mudanças acusou alvos de 24 px no tablet e no celular.
- Depois de apagar CSS, confira o balanço de chaves de todo arquivo .css (o script do Chefe na v91: conta `{` e `}` sem os comentários).
- Achado de "alvo pequeno" que já tinha sido corrigido antes: procure primeiro CSS quebrado, não a regra.

## 36. Atalho que preenche uma série: a primeira data ocupada não apaga a série
Na v91, o guia passou a não escolher a hora que não cabe (certo para o Agendar comum). Mas o "Marcar as próximas sessões" do pacote
propõe a semana seguinte, mesmo horário; na sexta 17h a semente tinha outra paciente nesse horário e o guia abria sem hora e, por isso,
sem o "Repetir": um Agendar comum, sem a série que a pessoa pediu.
- Regra nova de "não cabe" no guia: confira cada entrada que chega preenchida (pacote, retorno, livre clicado, encaixe), não só a do clique.
- Na série, a data ocupada sai da prévia ("nada é marcado por cima"); a hora fica e o aviso diz isso.
- Teste: `FluxoPacienteNovoEAgendarTests.Proximas_sessoes_do_pacote_com_a_primeira_data_ocupada_mantem_a_serie_e_avisa` (falha sem a correção).

## 37. Botão ocupado não usa `disabled`: perde o foco
Na v91 e na v92, o robô das mudanças achou "o foco não volta ao botão depois de fechar o pop-out com Esc" em Novo convênio e Nova guia.
O `Botao` ficava `disabled` enquanto o clique rodava (lendo dados antes de abrir o pop-out); botão desabilitado perde o foco, o pop-out
guardava o `body` como origem e o Esc não tinha para onde voltar.
- `Botao` ocupado: `aria-disabled="true"` + `aria-busy`, sem `disabled` (o 2º clique já é barrado no código). `disabled` só no
  `Desabilitado`, no `Feito` e no botão de enviar formulário ocupado.
- Teste de tela de botão ocupado confere `aria-disabled`, nunca `disabled`.

## 38. Pop-out tirado da tela com `@if` também devolve o foco
Na Nova guia (`/faturamento/guias`), quem hospeda usa `@if (_novaAberta) { <NovaGuia /> }`, e a NovaGuia tem `<Flutuante Aberto="true">`.
Ao fechar, o Flutuante sai da tela sem nunca ver `Aberto` falso, e só esse caminho chamava `cdml.devolverFoco`. O foco não voltava ao
botão "Nova guia". A CamadaDeDialogos faz o mesmo.
- Correção geral: o Flutuante devolve o foco também ao ser descartado ainda aberto (`DisposeAsync`), uma vez só.
- Robô das mudanças acusou "o foco não volta": veja se o pop-out sai por `@if` antes de procurar o botão (lição 37).
- Na mesma tela, o passeio ao acaso achou o menu do chip "Tipo" saindo pela borda direita em 1366 (rolagem de lado). O menu do chip
  (`MenuDeChip`) era sempre `left: 0`; agora `cdml.alinharMenu` o alinha pela direita do chip quando não cabe.
- Testes: `ComponentesTests.Flutuante_tirado_da_tela_ainda_aberto_devolve_o_foco_uma_vez` e `Menu_do_chip_pede_o_alinhamento_ao_abrir_uma_vez_por_abertura`.

## 39. `col-folga` é para a coluna que estica e corta, não para rótulo curto
Na v93, Recebimentos pôs `col-folga` no rótulo da linha ("Forma de pagamento") para ele virar o título do cartão no celular. Fora do
celular, `col-folga` tem `max-width: 0` (estica e corta com reticências dentro de `.celula`); sem `.celula`, o texto passou por cima da
coluna ao lado a 768 — o robô das mudanças acusou "texto sobreposto".
- Rótulo curto que deve ser o título do cartão: `col-folga col-folga--rotulo` (largura do conteúdo, sem corte).
- Coluna que estica (nome longo): `col-folga` com o texto dentro de `<Celula>`.
- (v93, 2ª falha) Rótulo em `col-folga--rotulo` não quebra: a coluna seguinte, de texto longo, precisa de `quebra quebra--livre`, senão a tabela alarga e empurra as ações para fora da caixa no tablet (TodasAsTelas a 768: "passa da caixa").

## 40. Padrão que já derrubou o CI é conferido antes do build, por script
O dono, na v93: "Por que toda hora aparece erro de CI por botões e escritas?". Só na v93 foram 4 CIs vermelhos por padrões que já
tinham lição (35, 37, 38 e 39), e cada um custava um build inteiro e uma volta de robôs para aparecer.
- `tools/conferir-padroes.py` lê os arquivos (sem compilar) e reprova em segundos, no job `conferencias`, que o build, os testes e os
  robôs agora esperam. Confere: chaves do CSS (35); `col-folga` sem `<Celula>`, e a coluna depois de `col-folga--rotulo` sem `quebra`
  (39); `<button>` com `disabled` amarrado ao ocupado fora do `Botao` (37); o `Flutuante` devolve o foco no `DisposeAsync`, e
  ninguém faz a própria janela com `aria-modal` nem chama `cdml.abrirFlutuante`/`devolverFoco` (38); `{chave}` e `{{…}}` crus e as
  palavras difíceis do adendo D em texto de tela de `.razor`; "(exemplo)", "(fictício)" e "(fictícia)" em dado da prévia.
- Rode antes de mandar (seção 10, item 1). Erro dele: corrija. Se for mesmo preciso, justifique NA LINHA, com motivo:
  `// palavra-tecnica-justificada: <por quê>` (ou `@* … *@` no .razor) para palavra; `padrao-justificado: <por quê>` para o resto.
- `tools/padroes-conhecidos.json` guarda o que já existia em 29/11, cada item com dono e motivo. Só desce: corrigiu, tire a linha
  (o script avisa). Nunca acrescente uma linha para aceitar algo novo.
- Regra nova = pasta nova em `tools/padroes-provas/` com o erro plantado; `python3 tools/conferir-padroes.py --provar` confere que
  cada regra reprova o erro e que a pasta `limpo` (o jeito certo) passa. O CI roda a prova junto.
- Lição nova sobre padrão de tela? Pergunte se dá para virar regra deste script antes de escrever só o texto.

## 41. Espere o que a tela precisa, com o prazo do `Esperar`: o 1 s do bUnit não basta no CI
- Rodada v96 (#290, #291). Dois testes de tela caíam só no CI carregado. Para achar, a latência da prévia (`Espera.Curta`, 120 ms)
  foi esticada, num experimento local, para um sorteio de 0 a 800 ms. Assim, o que cai às vezes no CI cai aqui em poucas rodadas.
- Recebimento em frase: a tela pegava a conta da última vez antes de a lista de contas chegar. Sem a lista, a conta caía, e uma
  resposta atrasada apagava a forma já escolhida. Corrigido no componente: a "última vez" espera a lista de contas e só preenche o
  que está vazio. A prova segura a resposta do serviço num `TaskCompletionSource` até o teste agir, e falha sem a correção.
- `WaitForElement`, `WaitForState` e `WaitForAssertion` sem prazo esperavam 1 s, o padrão do bUnit, contra 5 s do `Esperar`.
  Agora o `ContextoDasTelas` põe o `DefaultWaitTimeout` em `Prazo` (5 s), o mesmo prazo para toda espera.
- Ao escrever o teste: espere o sinal que só aparece DEPOIS da leitura toda, não o que aparece no começo dela.
- Ao corrigir a tela: resposta de serviço que chega depois não apaga o que a pessoa já escolheu.

## 42. Atributo a mais num componente nosso derruba a tela: o componente captura, ou a tela não passa
- Produção, 30/11, 08:28: a aba Regras de repasse do profissional caiu 3 vezes. A tela passava `data-sem-regras` ao `<EstadoVazio>`,
  que não tinha `[Parameter(CaptureUnmatchedValues = true)]`. Erro do Blazor: "EstadoVazio does not have a property matching the
  name 'data-sem-regras'". Compila e passa no build. Só cai quando a tela desenha aquele ramo (profissional sem regra), e isso
  estava no ar desde a v93. A mesma regra achou a aba Valores e repasse para quem não tem permissão (`data-valores-sem-permissao`).
- Vale para qualquer atributo que não seja parâmetro: `data-…`, `aria-…`, `id`, `class`, `@onclick` e nome de parâmetro errado.
- Componente que recebe marca da tela leva `[Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? Atributos`
  e `@attributes="Atributos"` no elemento de fora. Ponha o `@attributes` ANTES do `class` do componente, para o `class` dele valer.
- `tools/conferir-padroes.py`, regra `atributo-solto`, confere isso em segundos no job `conferencias`, para todo `.razor` do projeto.
  Exceção só com `padrao-justificado: <por quê>` na linha.
- O teste de tela cobre o ramo que só aparece com um dado ou uma permissão: sem regra, sem permissão, lista vazia.

## 22. Robô "verde" em menos de 1 s foi pulado, não rodou
Robô local só vale com a variável dos robôs (ex.: `CDML_ROBOS=roteiro`) no MESMO comando do `dotnet test` e com
`--logger "console;verbosity=normal"`. A prova é o trecho com os "Passo …" e a duração em segundos. "Passed … < 1 ms"
num robô Playwright quer dizer que ele foi pulado (01/12, item 2 da Clínica e v98-3/v98-4 do Design).

## 43. Coluna nova em lista larga: confira também 768 (tablet), não só 1366, 1024 e 360

- O que aconteceu (v99, 01/12): a Recepção do dia ganhou uma coluna de WhatsApp. O teste local cobriu 1366, 1024 e 360 e passou. No CI, o robô das mudanças, que roda 1366, 768 e 390, achou 6 textos sobrepostos a 768: a coluna nova espremeu a do paciente.
- Regra: antes de pôr coluna nova numa lista, prefira um botão-ícone na linha ou o menu "…". Se precisar mesmo da coluna, rode localmente o robô das mudanças com `CDML_ROBOS_ROTAS=<rota>` (1366, 768 e 390) e o robô da tela em 1024.

## 44. Teste que marca horário "hoje" usa relógio parado, nunca o relógio de verdade

- O que aconteceu (v100, 02/12): o teste AgendaPorEventoTests marcava um encaixe às 22h de "hoje" pelo relógio real. O CI rodou às 21h59 em Brasília, a regra "este horário já passou" recusou a marcação e o teste caiu sem nenhum defeito no código.
- Regra: teste que marca, remarca ou confere horário do dia usa `RelogioParado` (12/11/2026, 10h), em TelasSobreOBanco.CriarAsync(s => s.AddSingleton<IRelogio>(new RelogioParado())), ou um horário calculado a partir do relógio do teste. Nunca use hora fixa com o relógio real.

## 45. Reprovação da carga precisa do registro do servidor no artefato

- O que aconteceu (v101, 02/12): a carga reprovou por 1 "nao-ficou-pronta" em /recepcao/pacientes (1 de 765 medidas). O retrato tirado depois do tempo esgotado mostrava a tela JÁ pronta (título, nada carregando) e o servidor não tinha nenhum "fail:". Para achar a causa, faltou o servidor.log da carga: com `CDML_CARGA_SAIDA` relativo, a pasta caía dentro de `bin/` e o artefato subiu sem ela.
- Regra: pasta de saída de robô no CI é caminho absoluto (`${{ github.workspace }}/TestResults/...`). Confira no zip do artefato que o relatório e o servidor.log estão lá.
- A carga agora diz QUANDO a tela ficou pronta depois do tempo esgotado ("pronta só em N s" ou "nem em 60 s") e lista os "warn:" do servidor na janela (não reprovam). A tela lenta continua reprovando.
