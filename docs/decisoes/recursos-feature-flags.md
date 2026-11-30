# Recursos (feature flags no banco)

Pedido do dono (19/11 e 20/11/2026): ligar e desligar partes do sistema sem publicar de novo. Tela: Configuração › Recursos,
só do Master.

## Decisão

- **Catálogo em código, estado no banco.** `CatalogoDeRecursos` (domínio) lista chave estável, nome, descrição, área e o
  padrão (todos ligados: o comportamento de hoje não muda). O banco guarda só o que alguém mudou: `RegrasDeRecurso` (uma
  linha por recurso, escopo e alvo; índice único) e `MudancasDeRecurso` (trilha só-acrescenta: quem, quando, de/para,
  motivo). Recurso desconhecido vale ligado.
- **Uma decisão, um lugar.** `DecisaoDoRecurso`: usuário > perfil > ambiente > padrão do catálogo. Paciente no portal não é
  usuário da equipe: vale o ambiente e o padrão.
- **Uma pergunta.** `IServicoDeRecursos.EstaLigadoAsync(chave)` (e `DesligadosAsync()` para o menu), com retrato em memória
  de até 30 s, descartado a cada mudança: a mudança vale na hora.
- **Rota e menu num lugar.** `RotasDosRecursos` liga rota a recurso: a moldura tira o item do menu, da barra de baixo e do
  Ctrl K e mostra "Recurso desligado pela clínica" no lugar da tela; o layout do portal faz o mesmo.
- **Só o Master.** Permissão `Acessos.Recursos`: pela classificação existente, permissão do módulo Acessos não se dá a outro
  perfil nem a pessoa.

## Opções consideradas

| Opção | UX | DX | CX | UI |
|---|---|---|---|---|
| **Catálogo em código + regras no banco (escolhida)** | muda na hora, com trilha | chave nova é uma linha de código e um uso; sem semente | nada some sem querer (padrão ligado) | uma tela, abas por área |
| Tabela com todos os recursos semeada no banco | igual | semente idempotente a manter em cada instalação; chave órfã | risco de recurso sem linha ficar desligado | igual |
| Configuração no `appsettings` | pede publicar | simples | contradiz o pedido (sem deploy) | sem tela |

## As quatro lentes

- **UX:** o Master liga e desliga num interruptor; desligar pede confirmação simples; quem perde o recurso vê o aviso, nunca
  um erro.
- **DX:** regra num lugar (`DecisaoDoRecurso`), teste de domínio, de banco (padrão, perfil, usuário, cache, auditoria) e de
  tela (rota desligada, menu sem o item).
- **CX:** sem custo nem serviço externo; o padrão é ligado, então publicar não muda o dia de ninguém.
- **UI:** design system v6, componente novo `Interruptor` (tokens, 48 px no celular), detalhe em pop-out grande.

## Migração

Tabelas novas `RegrasDeRecurso` e `MudancasDeRecurso` (aditiva). O `BancoCdml` está mapeado; a migração é gerada na rodada.

## Liberar aos poucos (v98, plano aprovado pelo dono em 30/11/2026, item 4)

- **Função nova nasce em teste.** Entra no catálogo com `NovoDesde` (a rodada) e `LigadoPorPadrao: false`. Os recursos de
  antes da v98 seguem ligados por padrão: o dia de quem já usava não muda. O teste `CatalogoDaLiberacaoTests` barra recurso
  novo sem essas duas marcas.
- **Os passos, no pop-out do recurso** (Configuração › Recursos): **Só para mim** (regra do usuário de quem está na tela),
  **Liberar para o perfil** (regra do perfil), **Para todos** (o ambiente no estado ligado e as exceções de perfil e de usuário
  saem) e **Recolher** (o ambiente desligado e as exceções saem: ninguém vê; pede confirmação). Nenhuma regra nova de decisão:
  os passos só combinam as regras de `DecisaoDoRecurso`.
- **Um passo, um salvamento.** Ou o passo inteiro vale, ou nada muda. Cada regra mexida entra na trilha (`MudancasDeRecurso`)
  e na auditoria (`recurso.mudou`), com o motivo escrito ou o padrão do passo.
- **Para quem.** A lista e o pop-out mostram para quantas pessoas ativas o recurso está ligado agora ("Ninguém",
  "Em teste: 3 de 12 pessoas", "Todos (12)"), pela mesma decisão (`AlcanceDoRecurso`).
- **Como usar numa função nova:** a chave nova no catálogo com `NovoDesde`, e a tela pergunta
  `IServicoDeRecursos.EstaLigadoAsync(chave)` (ou entra em `RotasDosRecursos`, se for uma rota inteira).

| Lente | O que muda |
|---|---|
| UX | O Master testa sozinho, passa para um perfil e abre para todos em 3 cliques; "Recolher" desfaz em 1, sem publicar. |
| DX | Uma regra de decisão (`DecisaoDoRecurso`); o passo mora em `ServicoDeRecursos.Liberacao.cs`; o teste do catálogo obriga a marca de função nova. |
| CX | Função nova não chega a todo mundo de surpresa; o erro de uma função nova atinge só quem a testa. Sem custo e sem serviço externo. |
| UI | Uma seção no pop-out que já existia e a coluna "Para quem" na lista; botões e selo do design system v6. |

Migração: nenhuma (as tabelas `RegrasDeRecurso` e `MudancasDeRecurso` já existem).
