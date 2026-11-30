/* CDML · o mínimo de navegador que o Blazor não faz sozinho: o tema guardado, atalhos de teclado
   (Ctrl K, /, j/k, Enter, G e a letra do menu), foco ao abrir e fechar o que flutua, e a contagem do valor na primeira carga.
   Todo tempo vem do CSS (tokens): com "reduzir movimento" ligado, a contagem não acontece. */
(function () {
  'use strict';
  var raiz = document.documentElement;
  var moldura = null;
  /* As listas vivas, cada uma com o número que o registro devolveu. Soltar é pelo número: a referência que o .NET manda
     chega como um objeto JS novo a cada chamada, e a comparação por identidade nunca soltava (achado do robô explorador). */
  var listas = [];
  var ultimaLista = 0;
  var ultimoFoco = null;
  /* v98 (foco completo do pop-out, lição 38): o controle que a pessoa ACIONOU por último (clique, toque ou Enter) é só uma
     RESERVA para "quem abriu". Se na hora do desenho o foco ainda está nele (o caso normal), nada muda. Ela vale só quando o
     foco mudou DEPOIS da ação (outro componente puxou o foco: a ajuda "?" que acabou de abrir) ou ficou na página (Safari não
     foca o botão clicado). A camada de "clique fora" e o véu apagam a reserva: fecham, não abrem. Conta de eventos, não relógio:
     dois eventos no mesmo milissegundo continuam em ordem. */
  var acionado = null;
  var acionadoNo = 0;
  var acionadoEm = 0;
  var focoNo = 0;
  var eventos = 0;
  document.addEventListener('focusin', function () { focoNo = ++eventos; }, true);
  document.addEventListener('click', function (e) {
    var alvo = e.target && e.target.closest
      ? e.target.closest('button, a[href], [role=button], [role=tab], [role=menuitem], summary, [tabindex]')
      : null;
    acionado = alvo && !alvo.matches('.popout-fora, .veu, [aria-hidden=true]') ? alvo : null;
    acionadoNo = ++eventos;
    acionadoEm = Date.now();
  }, true);

  function quemAbriu(caixa) {
    var agora = document.activeElement;
    var r = acionado;
    acionado = null;
    if (!r || r === agora || Date.now() - acionadoEm > 2000 || !document.body.contains(r) || (caixa && caixa.contains(r))) return agora;
    var semFoco = !agora || agora === document.body || agora === document.documentElement;
    return semFoco || focoNo > acionadoNo ? r : agora;
  }

  function digitando() {
    var a = document.activeElement;
    return a && (/INPUT|TEXTAREA|SELECT/.test(a.tagName) || a.isContentEditable);
  }

  function algoFlutuando() { return !!document.querySelector('.sobreposto, .comando'); }

  function botaoPrincipalDaPagina() {
    var achados = Array.prototype.filter.call(document.querySelectorAll('[data-acoes-da-pagina] .botao--principal'), function (b) {
      return !b.disabled && b.getAttribute('aria-disabled') !== 'true' && b.getClientRects().length > 0;
    });
    return achados.length === 1 ? achados[0] : null;
  }

  /* Abaixo de 1024: celular e tablet (o trilho sai, a barra do setor rola de lado e a barra flutuante aparece). */
  var estreita = window.matchMedia('(max-width: 1023px)');

  /* O "Mais" das funções (details): fecha com Esc (o foco volta para ele), com clique fora e ao escolher uma função. */
  function fecharMais(focar) {
    var aberto = document.querySelector('[data-mais-funcoes][open]');
    if (!aberto) return false;
    aberto.removeAttribute('open');
    if (focar) aberto.querySelector('summary').focus();
    return true;
  }
  document.addEventListener('keydown', function (e) {
    if (e.key === 'Escape' && fecharMais(true)) { e.preventDefault(); e.stopPropagation(); }
  }, true);
  /* v94 (robô das mudanças, Entradas e saídas em 1366): o pop-out abriu enquanto o foco estava atrás dele (um menu de chip que
     pegou o foco depois). O Esc dado fora do pop-out de cima chega a ele do mesmo jeito: quem está atrás fecha o que é seu, e o
     pop-out decide (o diálogo de confirmação não fecha com Esc). */
  function sobrepostoDeCima() {
    var abertos = Array.prototype.filter.call(document.querySelectorAll('.sobreposto:not([data-fantasma])'), function (s) { return s.getClientRects().length > 0; });
    return abertos.length ? abertos[abertos.length - 1] : null;
  }
  document.addEventListener('keydown', function (e) {
    if (e.key !== 'Escape' || e.cdmlRepassado) return;
    var topo = sobrepostoDeCima();
    if (!topo || topo.contains(e.target)) return;
    setTimeout(function () {
      if (!topo.isConnected) return;
      var ev = new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', bubbles: true, cancelable: true });
      ev.cdmlRepassado = true;
      (topo.querySelector('[data-flutuante]') || topo).dispatchEvent(ev);
    }, 0);
  }, true);
  document.addEventListener('click', function (e) {
    var aberto = document.querySelector('[data-mais-funcoes][open]');
    if (!aberto) return;
    if (!aberto.contains(e.target) || (e.target.closest && e.target.closest('.funcoes__mais-lista a'))) aberto.removeAttribute('open');
  }, true);

  var atalhoG = 0;
  document.addEventListener('keydown', function (e) {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
      e.preventDefault();
      /* Nunca pop-out sobre pop-out (regra do dono): com um pop-out aberto, o Ctrl K não abre a busca por cima; feche o pop-out
         (Esc) e use o Ctrl K. Com a própria busca aberta, segue como era. */
      if (document.querySelector('.sobreposto:not([data-fantasma])')) return;
      if (moldura) moldura.invokeMethodAsync('AbrirComando');
      return;
    }
    /* No campo segmentado (CampoSegmentado), setas, Home e End trocam a escolha: não rolam a página nem a janela em volta.
       Vem antes do "algo flutuando" porque o segmentado mora dentro de pop-outs. */
    if (e.target && e.target.closest && e.target.closest('.segmentos') && !e.ctrlKey && !e.metaKey && !e.altKey
        && /^(ArrowLeft|ArrowRight|ArrowUp|ArrowDown|Home|End)$/.test(e.key)) {
      e.preventDefault();
      return;
    }
    if (digitando() || algoFlutuando() || e.ctrlKey || e.metaKey || e.altKey) return;
    /* Na paginação (docs/design-system/listas.md), setas, Home, End e PageUp/PageDown são dela: troca de página sem rolar nada. */
    var t = e.target;
    if (t && t.closest && t.closest('.paginacao')) {
      if (/^(ArrowLeft|ArrowRight|Home|End|PageUp|PageDown)$/.test(e.key)) e.preventDefault();
      return;
    }
    /* "G e a letra" (como no Linear): G R abre a Recepção do dia, G A a Agenda… A letra vem do menu (data-atalho no
       link, MenuDoSistema.Atalho), então só leva a tela que a pessoa pode abrir. A segunda tecla vale por 1,5 s. */
    if (atalhoG && Date.now() - atalhoG < 1500 && /^[a-z]$/i.test(e.key)) {
      atalhoG = 0;
      var destino = document.querySelector('[data-menu-do-sistema] [data-atalho="G ' + e.key.toUpperCase() + '"]');
      if (destino) { e.preventDefault(); destino.click(); }
      return;
    }
    if (e.key === 'g' || e.key === 'G') { atalhoG = Date.now(); return; }
    /* N: o ato principal da tela (Agendar, Novo paciente, Nova guia), o botão principal do cabeçalho
       (CabecalhoDaPagina, data-acoes-da-pagina). Só com um botão principal à vista e habilitado; com zero ou dois, nada. */
    if (e.key === 'n' || e.key === 'N') {
      var principal = botaoPrincipalDaPagina();
      if (principal) { e.preventDefault(); principal.click(); }
      return;
    }
    if (e.key === '?') { e.preventDefault(); if (moldura) moldura.invokeMethodAsync('AbrirAtalhos'); return; }
    if (e.key === '/') {
      var b = document.querySelector('[data-busca]');
      if (b) { e.preventDefault(); b.focus(); }
      return;
    }
    var lista = listas.length ? listas[listas.length - 1].ref : null;
    if (!lista) return;
    if (e.key === 'j' || e.key === 'ArrowDown') { e.preventDefault(); lista.invokeMethodAsync('Mover', 1); }
    else if (e.key === 'k' || e.key === 'ArrowUp') { e.preventDefault(); lista.invokeMethodAsync('Mover', -1); }
    else if (e.key === 'PageDown') { e.preventDefault(); lista.invokeMethodAsync('MudarDePagina', 1); }
    else if (e.key === 'PageUp') { e.preventDefault(); lista.invokeMethodAsync('MudarDePagina', -1); }
    else if (e.key === 'Enter') {
      /* Com o foco na própria linha, a ação é a daquela linha; fora de qualquer controle (a página, o título), a da
         linha escolhida. Enter num botão, link ou aba é do botão, do link ou da aba. */
      var a = document.activeElement;
      if (a && a.matches && a.matches('tr[data-linha]')) { e.preventDefault(); lista.invokeMethodAsync('AbrirLinha', a.getAttribute('data-linha')); }
      else if (!a || !a.closest || !a.closest('a, button, summary, [role=tab], [role=option], [role=button], [tabindex="0"]')) { e.preventDefault(); lista.invokeMethodAsync('Abrir'); }
    }
  });

  /* Pop-out que não cabe embaixo abre em cima (se couber); nunca sai cortado. No celular o CSS faz dele uma folha.
     A caixa que conta é a parte À VISTA da janela e de quem rola por dentro (a grade da Agenda, a lista de layout fixo):
     se o pop-out não couber nela nem embaixo nem em cima, ele sai da caixa e fica preso à janela (position: fixed), ao lado
     do gatilho, e acompanha quando a caixa rola. */
  var MARGEM = 8;
  function caixaVisivel(el) {
    var c = { top: 0, left: 0, bottom: window.innerHeight, right: window.innerWidth };
    for (var p = el.parentElement; p && p !== document.body; p = p.parentElement) {
      var s = getComputedStyle(p);
      if (/(auto|scroll|hidden|clip)/.test(s.overflowY + ' ' + s.overflowX)) {
        var r = p.getBoundingClientRect();
        c = { top: Math.max(c.top, r.top), left: Math.max(c.left, r.left), bottom: Math.min(c.bottom, r.bottom), right: Math.min(c.right, r.right) };
      }
    }
    return c;
  }
  function cabe(r, c) { return r.top >= c.top && r.bottom <= c.bottom && r.left >= c.left && r.right <= c.right; }
  function soltar(el) {
    if (!el.hasAttribute('data-popout-fixo')) return;
    el.removeAttribute('data-popout-fixo');
    ['position', 'top', 'left', 'right', 'bottom', 'width', 'maxHeight', 'overflowY'].forEach(function (k) { el.style[k] = ''; });
  }
  function prender(el) {
    var a = el.parentElement.getBoundingClientRect();
    var r = el.getBoundingClientRect();
    var alto = Math.min(r.height, window.innerHeight - 2 * MARGEM);
    var topo = a.bottom + MARGEM;
    if (topo + alto > window.innerHeight - MARGEM) topo = a.top - MARGEM - alto >= MARGEM ? a.top - MARGEM - alto : Math.max(MARGEM, window.innerHeight - MARGEM - alto);
    var esq = a.left;
    if (esq + r.width > window.innerWidth - MARGEM) esq = Math.max(MARGEM, Math.min(a.right, window.innerWidth - MARGEM) - r.width);
    el.setAttribute('data-popout-fixo', '');
    // A largura medida fica fixa: preso à janela, "width: max(100%, …)" passaria a contar a janela inteira e o pop-out
    // cresceria depois da conta, saindo pela borda (UF do profissional em 1024).
    el.style.width = r.width + 'px';
    el.style.position = 'fixed'; el.style.top = topo + 'px'; el.style.left = esq + 'px'; el.style.right = 'auto'; el.style.bottom = 'auto';
    if (alto < r.height) { el.style.maxHeight = alto + 'px'; el.style.overflowY = 'auto'; }
  }
  function posicionarPopout(el) {
    if (!el || !el.parentElement) return;
    soltar(el);
    el.classList.remove('popout--cima-auto');
    if (getComputedStyle(el).position === 'fixed') return;
    var c = caixaVisivel(el);
    if (cabe(el.getBoundingClientRect(), c)) return;
    var ancora = el.parentElement.getBoundingClientRect();
    var r = el.getBoundingClientRect();
    if (r.bottom > c.bottom && ancora.top - c.top > r.height + MARGEM) {
      el.classList.add('popout--cima-auto');
      if (cabe(el.getBoundingClientRect(), c)) return;
      el.classList.remove('popout--cima-auto');
    }
    prender(el);
  }
  /* O pop-out preso à janela acompanha o gatilho quando a grade ou a lista rola por dentro. */
  document.addEventListener('scroll', function () {
    document.querySelectorAll('.popout[data-popout-fixo]').forEach(function (el) { soltar(el); prender(el); });
  }, true);

  /* Pop-out de escolha (CampoEscolha): Enter e as setas na busca escolhem e andam na lista; não enviam o formulário nem
     movem o cursor do texto. Fica na captura para valer antes de qualquer outro atalho. */
  document.addEventListener('keydown', function (e) {
    var t = e.target;
    if (!t || !t.closest) return;
    var dentro = t.closest('[data-escolha-popout]');
    if (!dentro) return;
    if (e.key === 'Enter' || e.key === 'ArrowDown' || e.key === 'ArrowUp' || (t.getAttribute('role') === 'listbox' && (e.key === ' ' || e.key === 'Home' || e.key === 'End' || e.key === 'ArrowLeft' || e.key === 'ArrowRight'))) e.preventDefault();
  }, true);

  window.cdml = {
    posicionarPopout: posicionarPopout,
    /* v93 (robô das mudanças, filtro "Tipo" das Guias em 1366): o menu do chip abre alinhado à esquerda do chip; perto da borda
       direita, saía da janela e criava rolagem de lado. Se não cabe, alinha pela direita do chip (o CSS já faz isso no cabeçalho). */
    alinharMenu: function (el) {
      if (!el) return;
      el.style.left = ''; el.style.right = '';
      if (el.getBoundingClientRect().right <= document.documentElement.clientWidth - MARGEM) return;
      el.style.left = 'auto'; el.style.right = '0';
    },
    /* D029 (dossiê, 20/11): a Agenda abre no que importa agora. No dia de hoje, a linha do "agora" fica no terço de cima da
       janela; noutro dia (ou fora do horário da grade), o primeiro paciente do dia. Sem nada disso, fica onde está. */
    /* Chat da equipe: Enter envia (pede o envio do formulário), Shift+Enter quebra a linha. Liga uma vez por campo. */
    enviarComEnter: function (seletor) {
      var el = document.querySelector(seletor);
      if (!el || el.getAttribute('data-enter-ligado')) return;
      el.setAttribute('data-enter-ligado', '1');
      el.addEventListener('keydown', function (e) {
        if (e.key !== 'Enter' || e.shiftKey || e.isComposing) return;
        e.preventDefault();
        var f = el.closest('form');
        if (f && f.requestSubmit) f.requestSubmit();
      });
      el.focus();
    },
    irParaAgoraNaAgenda: function () {
      var grade = document.querySelector('.grade-agenda');
      if (!grade) return;
      /* D029 (dossiê 6): os horários rolam DENTRO da grade (agenda.css, layout fixo), não na janela; rolar a janela deixava
         a grade em 08:00. Rola a grade na vertical até o "agora" (ou o primeiro paciente) e, na horizontal, até a coluna do
         primeiro paciente que ainda vem: no celular é um profissional por tela, e a primeira coluna pode estar vazia. */
      var agora = grade.querySelector('[data-agora]');
      var blocos = Array.prototype.slice.call(grade.querySelectorAll('.grade-agenda__bloco'));
      blocos.sort(function (a, b) { return a.getBoundingClientRect().top - b.getBoundingClientRect().top; });
      var limite = agora ? agora.getBoundingClientRect().top : -Infinity;
      var proximo = blocos.filter(function (b) { return b.getBoundingClientRect().bottom >= limite; })[0] || blocos[0];
      var alvo = agora || proximo;
      if (!alvo) return;
      var reduzido = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
      var g = grade.getBoundingClientRect();
      var canto = grade.querySelector('.grade-agenda__canto');
      var eixo = canto ? canto.getBoundingClientRect().width : 0;
      var destino = { behavior: reduzido ? 'auto' : 'smooth' };
      if (grade.scrollHeight > grade.clientHeight) {
        destino.top = Math.max(0, grade.scrollTop + alvo.getBoundingClientRect().top - g.top - Math.round(grade.clientHeight / 3));
      }
      if (proximo && grade.scrollWidth > grade.clientWidth) {
        var c = proximo.getBoundingClientRect();
        if (c.left < g.left + eixo || c.right > g.right) destino.left = Math.max(0, grade.scrollLeft + c.left - g.left - eixo);
      }
      grade.scrollTo(destino);
      /* Janela baixa (a grade no mínimo de 320 e a página rolando): a página também leva o alvo à vista. */
      var rolador = grade.closest('.pagina');
      if (rolador && rolador.scrollHeight > rolador.clientHeight) grade.scrollIntoView({ block: 'nearest', behavior: destino.behavior });
    },
    /* Recusa com campo marcado (QA do Design, 20/11): o foco vai ao primeiro campo com erro dentro da janela, e ele fica à vista
       (no celular, o e-mail ficava abaixo da dobra). Sem campo marcado, nada muda. */
    focarPrimeiroErro: function (seletor) {
      var raiz = (seletor && document.querySelector(seletor)) || document;
      var campo = raiz.querySelector('[aria-invalid="true"]');
      if (!campo) return;
      var reduzido = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
      campo.scrollIntoView({ block: 'center', behavior: reduzido ? 'auto' : 'smooth' });
      campo.focus({ preventScroll: true });
    },
    /* A opção ativa do pop-out de escolha fica à vista quando as setas passam do que a lista mostra. */
    mostrarOpcaoAtiva: function (id) {
      var el = id && document.getElementById(id);
      if (el && el.scrollIntoView) el.scrollIntoView({ block: 'nearest' });
    },
    /* A Recepção do dia abre na marca "Agora": a lista (que rola por dentro no computador) leva a linha para o alto, com a
       linha de cima ainda à vista; no celular (cartões, a página rola), a linha vem para o meio da tela. */
    rolarAte: function (seletor) {
      var el = document.querySelector(seletor);
      if (!el) return;
      var rol = el.closest('[data-lista-rolagem]');
      if (rol && rol.scrollHeight > rol.clientHeight + 1) {
        var cab = rol.querySelector('thead');
        var anterior = el.previousElementSibling;
        rol.scrollTop = Math.max(0, el.offsetTop - (cab ? cab.offsetHeight : 0) - (anterior ? anterior.offsetHeight : 0));
      } else if (el.getBoundingClientRect().top > window.innerHeight * 0.6) {
        el.scrollIntoView({ block: 'center' });
      }
    },
    iniciar: function (ref) {
      moldura = ref;
      return raiz.getAttribute('data-tema') || 'claro';
    },
    /* As funções do setor (MainLayout, barra do setor): no computador, o que não cabe na barra vai para "Mais". Marca
       data-fora na pílula e no item igual da lista do "Mais" (o CSS esconde uma e mostra o outro). Abaixo de 1024 as pílulas
       rolam de lado e nada é medido. Recalcula a cada desenho da moldura e quando a barra muda de largura. */
    funcoes: {
      caber: function () {
        var nav = document.querySelector('[data-funcoes]');
        if (!nav) return;
        if (!nav._observado && window.ResizeObserver) {
          nav._observado = true;
          new ResizeObserver(function () { cdml.funcoes.caber(); }).observe(nav);
        }
        var itens = nav.querySelectorAll('.funcoes__lista > li');
        var mais = nav.querySelectorAll('.funcoes__mais-lista > li');
        var caixaMais = nav.querySelector('.funcoes__mais');
        function marcar(i, fora) {
          [itens[i], mais[i]].forEach(function (el) { if (!el) return; if (fora) el.setAttribute('data-fora', ''); else el.removeAttribute('data-fora'); });
        }
        for (var i = 0; i < itens.length; i++) marcar(i, false);
        nav.removeAttribute('data-com-mais');
        nav.setAttribute('data-medido', '');
        if (estreita.matches) {
          // No celular as pílulas rolam de lado: a função aberta fica à vista (quem chega por um favorito vê onde está).
          var ativa = nav.querySelector('.funcoes__lista [aria-current="page"]');
          if (ativa) {
            var a = ativa.getBoundingClientRect(), n = nav.getBoundingClientRect();
            if (a.left < n.left || a.right > n.right) nav.scrollLeft += a.left - n.left - (n.width - a.width) / 2;
          }
          return;
        }
        if (!itens.length) return;
        var lista = nav.querySelector('.funcoes__lista');
        var vao = parseFloat(getComputedStyle(lista).columnGap) || 0;
        var larguras = Array.prototype.map.call(itens, function (li) { return li.getBoundingClientRect().width; });
        var total = larguras.reduce(function (a, b) { return a + b; }, 0) + vao * (itens.length - 1);
        var cabe = nav.clientWidth;
        if (total <= cabe) return;
        nav.setAttribute('data-com-mais', '');
        var livre = cabe - (caixaMais ? caixaMais.getBoundingClientRect().width + vao : 0);
        var usado = 0;
        for (var k = 0; k < itens.length; k++) {
          usado += larguras[k] + (k ? vao : 0);
          if (usado > livre) { for (var m = k; m < itens.length; m++) marcar(m, true); break; }
        }
      }
    },
    trocarTema: function () {
      var tema = raiz.getAttribute('data-tema') === 'escuro' ? 'claro' : 'escuro';
      raiz.setAttribute('data-tema', tema);
      document.cookie = 'cdml-tema=' + tema + '; path=/; max-age=31536000; samesite=lax';
      return tema;
    },
    baixar: function (nome, tipo, base64) {
      var bytes = Uint8Array.from(atob(base64), function (c) { return c.charCodeAt(0); });
      var url = URL.createObjectURL(new Blob([bytes], { type: tipo }));
      var a = document.createElement('a');
      a.href = url; a.download = nome; document.body.appendChild(a); a.click(); a.remove();
      setTimeout(function () { URL.revokeObjectURL(url); }, 1000);
    },
    /* A lista paginada (TabelaExtrato): a página mora no endereço (?pagina=2) sem recarregar a tela (replaceState: o
       Blazor não relê a tela, só o endereço muda, e voltar ou compartilhar cai na mesma página). */
    lista: {
      pagina: function (chave) {
        var n = parseInt(new URLSearchParams(location.search).get(chave) || '1', 10);
        return isNaN(n) || n < 1 ? 1 : n;
      },
      anotar: function (chave, n) {
        var url = new URL(location.href);
        if (n > 1) url.searchParams.set(chave, String(n)); else url.searchParams.delete(chave);
        if (url.href !== location.href) history.replaceState(history.state, '', url.href);
      },
      /* Página nova: a caixa volta para a primeira linha (sem pular a tela) e, depois de um clique, o foco vai para a lista. */
      topo: function (rolagem, focar) {
        if (!rolagem) return;
        rolagem.scrollTop = 0;
        if (focar) rolagem.focus({ preventScroll: true });
      },
      /* j/k: a linha escolhida fica à vista dentro da caixa que rola. */
      mostrar: function (corpo, chave) {
        if (!corpo) return;
        var linha = corpo.querySelector('tr[data-linha="' + (window.CSS && CSS.escape ? CSS.escape(chave) : chave) + '"]');
        if (linha) linha.scrollIntoView({ block: 'nearest' });
      }
    },
    registrarLista: function (ref) { ultimaLista += 1; listas.push({ numero: ultimaLista, ref: ref }); return ultimaLista; },
    soltarLista: function (numero) { listas = listas.filter(function (l) { return l.numero !== numero; }); },
    abrirFlutuante: function (caixa) {
      ultimoFoco = quemAbriu(caixa);
      if (!caixa) return;
      var foco = caixa.querySelector('[data-foco]') || caixa.querySelector('input:not([type=hidden]), select, textarea') || caixa.querySelector('button');
      // v89 (robô das mudanças): o [data-foco] pode estar num invólucro que não recebe foco (o grupo de um campo segmentado).
      // Aí vai para o primeiro focável dentro dele (a opção escolhida, se houver); e se mesmo assim o foco não entrou na janela,
      // fica na própria janela, para o Esc e o Tab seguirem nela.
      if (foco) foco.focus();
      if (foco && document.activeElement !== foco && !foco.contains(document.activeElement)) {
        var dentro = foco.querySelector('[aria-checked="true"], [aria-pressed="true"], [aria-selected="true"]')
          || foco.querySelector('a[href], button:not([disabled]), input:not([disabled]):not([type=hidden]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])');
        if (dentro) dentro.focus();
      }
      if (!caixa.contains(document.activeElement)) {
        if (!caixa.hasAttribute('tabindex')) caixa.setAttribute('tabindex', '-1');
        caixa.focus({ preventScroll: true });
      }
      // O Tab fica preso dentro da janela: do último volta ao primeiro, e o Shift+Tab do primeiro vai ao último.
      if (!caixa.dataset.focoPreso) {
        caixa.dataset.focoPreso = "1";
        caixa.addEventListener("keydown", function (e) {
          if (e.key !== "Tab") return;
          var lista = Array.prototype.filter.call(
            caixa.querySelectorAll('a[href], button:not([disabled]), input:not([disabled]):not([type=hidden]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])'),
            function (el) { return el.offsetParent !== null; });
          if (lista.length === 0) return;
          var primeiro = lista[0], ultimo = lista[lista.length - 1];
          if (e.shiftKey && document.activeElement === primeiro) { e.preventDefault(); ultimo.focus(); }
          else if (!e.shiftKey && document.activeElement === ultimo) { e.preventDefault(); primeiro.focus(); }
        });
      }
    },
    /** Foco no primeiro campo de um trecho que troca dentro da janela aberta (o cadastro na hora), sem mexer no foco que a janela devolve ao fechar. */
    /** v93: o foco num elemento pelo seletor (a célula de preço depois de fechar a edição); sem ele, nada acontece. */
    focar: function (seletor) {
      var el = seletor && document.querySelector(seletor);
      if (el) el.focus();
    },
    focarNoTrecho: function (trecho) {
      if (!trecho) return;
      var foco = trecho.querySelector('[data-foco]') || trecho.querySelector('input:not([type=hidden]), select, textarea, button');
      if (foco) foco.focus();
    },
    /** A janela continua aberta e o foco caiu no body (o botão clicado sumiu na releitura): volta para a janela, para o Esc e o Tab seguirem nela. */
    manterFocoNoFlutuante: function (caixa) {
      var ativo = document.activeElement;
      if (!caixa || !document.body.contains(caixa) || (ativo && ativo !== document.body && ativo !== document.documentElement)) return;
      caixa.focus({ preventScroll: true });
    },
    /** v96: a ajuda "?" (e quem mais focar a si mesmo depois de abrir) só leva o foco se ele não foi para outro lugar no meio
        do caminho: para dentro de um pop-out ou para outro controle que a pessoa já acionou. */
    focarSeLivre: function (el, dono) {
      var a = document.activeElement;
      if (!el || !document.body.contains(el)) return;
      var livre = !a || a === document.body || a === document.documentElement || a === el || (dono && dono.contains(a));
      if (livre) el.focus();
    },
    devolverFoco: function () {
      if (ultimoFoco && document.body.contains(ultimoFoco)) ultimoFoco.focus();
      ultimoFoco = null;
    }
  };
})();

/* D005 (dossiê, 20/11): faixa que rola de lado (abas, filtros em pílula, números do topo no celular) diz que há mais.
   Marca a faixa com data-mais-antes / data-mais-depois conforme o que ficou fora da vista; o CSS esmaece a borda desse
   lado (celular.css). Recalcula ao rolar a faixa, ao mudar o tamanho e quando a tela troca (Blazor reescreve o DOM). */
(function () {
  var SELETOR = '.segmentado--abas, .abas, .filtros, .grade:has(> .indicador), .barra-filtros__pilulas, .funcoes__lista';
  function marcar(el) {
    // v95.1: só a faixa que rola de verdade. No computador a faixa de filtros não rola (overflow visível): o menu de um chip
    // aberto (absoluto) aumentava o scrollWidth, a máscara entrava e cortava o próprio menu, que abria invisível.
    var ox = getComputedStyle(el).overflowX;
    var mais = ox !== 'visible' && ox !== 'clip' && el.scrollWidth - el.clientWidth > 1;
    var antes = mais && el.scrollLeft > 1;
    var depois = mais && el.scrollLeft + el.clientWidth < el.scrollWidth - 1;
    if (antes) el.setAttribute('data-mais-antes', ''); else el.removeAttribute('data-mais-antes');
    if (depois) el.setAttribute('data-mais-depois', ''); else el.removeAttribute('data-mais-depois');
  }
  var pendente = false;
  function todas() {
    if (pendente) return;
    pendente = true;
    requestAnimationFrame(function () {
      pendente = false;
      var lista;
      try { lista = document.querySelectorAll(SELETOR); } catch (e) { lista = document.querySelectorAll('.segmentado--abas, .abas, .filtros'); }
      lista.forEach(marcar);
      // v91: a porta (Serviços e preços tem 4 visões) rola de lado no celular; a visão aberta fica à vista, uma vez por tela.
      document.querySelectorAll('[data-porta] .segmentado').forEach(function (nav) {
        var ativa = nav.querySelector('[aria-current="page"]');
        if (!ativa || nav._ativaVista === ativa || nav.scrollWidth - nav.clientWidth <= 1) return;
        nav._ativaVista = ativa;
        var a = ativa.getBoundingClientRect(), n = nav.getBoundingClientRect();
        if (a.left < n.left || a.right > n.right) { nav.scrollLeft += a.left - n.left - (n.width - a.width) / 2; marcar(nav); }
      });
    });
  }
  document.addEventListener('scroll', function (e) {
    var el = e.target;
    if (el && el.nodeType === 1 && el.matches && (function () { try { return el.matches(SELETOR); } catch (x) { return false; } })()) marcar(el);
  }, true);
  window.addEventListener('resize', todas);
  document.addEventListener('DOMContentLoaded', function () {
    todas();
    new MutationObserver(todas).observe(document.body, { childList: true, subtree: true });
  });
})();

/* D065 (dossiê, onda 6): ao trocar de tela pela barra de baixo ou pelo menu, 1 a 3 s de tela parada sem sinal. Ao tocar num
   link do aplicativo, a página ganha data-navegando (barra de progresso fina no alto, aria-busy no conteúdo) até a tela nova
   desenhar (#conteudo muda) ou 8 s passarem. Uma vez, sem laço; com "reduzir movimento", a barra fica parada. */
(function () {
  var raiz = document.documentElement, relogio = 0, observador = null;
  function parar() {
    raiz.removeAttribute('data-navegando');
    var c = document.getElementById('conteudo'); if (c) c.removeAttribute('aria-busy');
    clearTimeout(relogio);
    if (observador) { observador.disconnect(); observador = null; }
  }
  document.addEventListener('click', function (e) {
    if (e.defaultPrevented || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
    var a = e.target && e.target.closest ? e.target.closest('a[href]') : null;
    if (!a || a.target === '_blank' || a.hasAttribute('download')) return;
    if (!a.closest('.barra-app, .trilho, .gaveta-setores, .app__conteudo')) return;
    var destino;
    try { destino = new URL(a.href, location.href); } catch (x) { return; }
    if (destino.origin !== location.origin || (destino.pathname === location.pathname && destino.search === location.search)) return;
    raiz.setAttribute('data-navegando', '');
    var c = document.getElementById('conteudo');
    if (c) {
      c.setAttribute('aria-busy', 'true');
      observador = new MutationObserver(function () { setTimeout(parar, 120); });
      observador.observe(c, { childList: true, subtree: true });
    }
    clearTimeout(relogio);
    relogio = setTimeout(parar, 8000);
  }, true);
})();


/* Conversas (dono, 21/11/2026): a conversa abre já na ÚLTIMA mensagem, e a mensagem nova leva junto quem já estava no fim.
   Quem subiu para ler o histórico fica onde está. Vale para toda lista [data-mensagens] (caixa de conversas do CRM e chat).
   Pulo direto, sem animação: "reduzir movimento" não muda nada. Observador do DOM, sem ida ao servidor. */
(function () {
  var PERTO = 64; // até 64 px do fim conta como "no fim" (8 × 8)
  var ultimaAberta = new WeakMap(), noFim = new WeakMap();
  function aoFim(lista) { lista.scrollTop = lista.scrollHeight; }
  function marcar(lista) { noFim.set(lista, lista.scrollHeight - lista.scrollTop - lista.clientHeight <= PERTO); }
  function conferir() {
    document.querySelectorAll('[data-mensagens]').forEach(function (lista) {
      var raiz = lista.closest('[data-conversas], .conversas, .chat') || lista.parentElement;
      var cab = raiz && raiz.querySelector('[data-conversa-aberta]');
      var chave = cab ? cab.getAttribute('data-conversa-aberta') : '';
      if (!lista.__cdmlRolagem) {
        lista.__cdmlRolagem = true;
        lista.addEventListener('scroll', function () { marcar(lista); }, { passive: true });
        aoFim(lista); ultimaAberta.set(lista, chave); marcar(lista); return;
      }
      if (ultimaAberta.get(lista) !== chave) { ultimaAberta.set(lista, chave); aoFim(lista); marcar(lista); return; }
      if (noFim.get(lista)) aoFim(lista);
    });
  }
  function iniciar() { new MutationObserver(conferir).observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-conversa-aberta'] }); conferir(); }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', iniciar); else iniciar();
})();

/* O pé de toda página impressa (dono, 23/11/2026; impressao-a4.css): os dados da clínica e "Impresso por X em dd/mm/aaaa às
   hh:mm" na caixa de margem do @page, ao lado de "Página X de Y". O RodapeDaImpressao (Blazor) manda o texto; a hora é a do
   momento de imprimir (beforeprint). Uma folha de estilo adotada (CSSOM): nada de <style> escrito na tela. */
(function () {
  'use strict';
  var base = null, folha = null;
  var semCaixas = typeof window.CSSMarginRule === 'undefined' || /Edg\//.test(navigator.userAgent);
  if (semCaixas) document.documentElement.classList.add('impressao-sem-caixas');
  function dois(n) { return (n < 10 ? '0' : '') + n; }
  // A hora da clínica (America/Sao_Paulo, a mesma do Formato.DataHora no servidor), nunca a do aparelho: um navegador em UTC
  // (o servidor da prévia, o PDF de prova) punha 15:15 no pé de uma folha gerada às 12:15 de Brasília (Chefe, 26/11/2026).
  function agora() {
    var d = new Date();
    try {
      var partes = new Intl.DateTimeFormat('pt-BR', { timeZone: 'America/Sao_Paulo', day: '2-digit', month: '2-digit', year: 'numeric',
        hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).formatToParts(d);
      var p = function (t) { var x = partes.find(function (y) { return y.type === t; }); return x ? x.value : ''; };
      return p('day') + '/' + p('month') + '/' + p('year') + ' às ' + p('hour') + ':' + p('minute');
    } catch (e) {
      return dois(d.getDate()) + '/' + dois(d.getMonth() + 1) + '/' + d.getFullYear() + ' às ' + dois(d.getHours()) + ':' + dois(d.getMinutes());
    }
  }
  function aspas(t) { return '"' + t.replace(/\\/g, '\\\\').replace(/"/g, '\\"').replace(/\n/g, '\\A ') + '"'; }
  function aplicar() {
    if (typeof CSSStyleSheet === 'undefined') return;
    if (base === null) base = '';
    var texto = base ? base + ' em ' + agora() : '';
    var css = '@page { @bottom-left { content: ' + aspas(texto) + '; } }';
    // Edge e Firefox (dono, 24/11/2026): sem caixas de margem, eles põem título, endereço, data e "1 of 1" na folha. Com a
    // margem do @page em zero não sobra lugar para isso; a margem passa para a folha e o pé vira um rodapé fixo.
    // SÓ na impressão (dono, 27/11/2026): no iPhone (Safari, sem caixas de margem) o pé aparecia na TELA, embaixo do menu.
    if (semCaixas) css = '@page { margin: 0; } @media print { html.impressao-sem-caixas body::after { content: ' + aspas(texto) + '; } }';
    try {
      if (!folha) { folha = new CSSStyleSheet(); document.adoptedStyleSheets = document.adoptedStyleSheets.concat([folha]); }
      folha.replaceSync(css);
    } catch (e) { /* navegador sem folha adotada: fica o pé só com a página */ }
  }
  // A página sem Blazor interativo (o documento do portal do paciente) deixa o texto num marcador escondido.
  function doMarcador() {
    var m = document.querySelector('[data-rodape-da-impressao]');
    if (m) { base = m.getAttribute('data-rodape-da-impressao') || ''; aplicar(); }
  }
  window.cdml = window.cdml || {};
  window.cdml.folha = { rodape: function (texto) { base = String(texto || ''); aplicar(); } };
  window.addEventListener('beforeprint', function () { if (base === null) doMarcador(); aplicar(); });
  if (semCaixas) aplicar();
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', doMarcador); else doMarcador();
  if (window.Blazor && window.Blazor.addEventListener) window.Blazor.addEventListener('enhancedload', doMarcador);
  else document.addEventListener('DOMContentLoaded', function () { if (window.Blazor && window.Blazor.addEventListener) window.Blazor.addEventListener('enhancedload', doMarcador); });
})();

/* A folha ao vivo (Documentos profissionais, 26/11/2026): a MESMA folha A4 da impressão (.declaracao, 210 × 297 mm), reduzida
   para caber na coluna do fluxo. Todo [data-folha-viva] ganha a escala (--folha-escala) pela largura da coluna, a altura reduzida
   e, no [data-folha-paginas] dele, "1 página" ou "2 páginas" pela altura útil da folha impressa (297 mm menos as margens do @page,
   18 e 24 mm). Com data-folha-zoom="real", a folha fica no tamanho de verdade (a coluna rola); com "pagina", a página A4 inteira
   cabe na altura que sobra na janela, centrada. Sem interop: observa o DOM. */
(function () {
  'use strict';
  var MM = 96 / 25.4, LARGURA = 210 * MM, ALTURA = 297 * MM, UTIL = (297 - 18 - 24) * MM, MARGENS = (18 + 24) * MM;
  var vistos = new WeakSet(), medidor = window.ResizeObserver ? new ResizeObserver(function (es) { es.forEach(function (e) { ajustar(e.target); }); }) : null;
  function ajustar(caixa) {
    var folha = caixa.querySelector(':scope > .declaracao');
    if (!folha) return;
    var zoom = caixa.getAttribute('data-folha-zoom');
    var escala = zoom === 'real' ? 1 : Math.min(1, caixa.clientWidth / LARGURA);
    if (zoom === 'pagina') {
      var janela = caixa.closest('[role=dialog]'), pe = janela ? janela.querySelector('.flutua__pe') : null;
      var fim = pe ? pe.getBoundingClientRect().top : window.innerHeight;
      var sobra = fim - caixa.getBoundingClientRect().top - 16;
      if (sobra > 160) escala = Math.min(escala, sobra / ALTURA);
    }
    caixa.style.setProperty('--folha-escala', String(escala));
    caixa.style.setProperty('--folha-recuo', zoom === 'pagina' ? Math.max(0, (caixa.clientWidth - LARGURA * escala) / 2) + 'px' : '0px');
    var alta = folha.offsetHeight;
    caixa.style.height = Math.ceil(alta * escala) + 'px';
    var paginas = Math.max(1, Math.ceil((alta - MARGENS - 1) / UTIL));
    var rotulo = caixa.parentElement && caixa.parentElement.querySelector('[data-folha-paginas]');
    var texto = paginas === 1 ? '1 página' : paginas + ' páginas';
    if (rotulo && rotulo.textContent !== texto) rotulo.textContent = texto;
    caixa.setAttribute('data-paginas', String(paginas));
  }
  function conferir() {
    document.querySelectorAll('[data-folha-viva]').forEach(function (caixa) {
      if (!vistos.has(caixa)) {
        vistos.add(caixa);
        if (medidor) { medidor.observe(caixa); var f = caixa.querySelector(':scope > .declaracao'); if (f) medidor.observe(f); }
      }
      ajustar(caixa);
    });
  }
  function iniciar() {
    var pendente = false;
    new MutationObserver(function () { if (pendente) return; pendente = true; requestAnimationFrame(function () { pendente = false; conferir(); }); })
      .observe(document.body, { childList: true, subtree: true, characterData: true, attributes: true, attributeFilter: ['data-folha-zoom'] });
    conferir();
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', iniciar); else iniciar();
})();

/* Exame DICOM (rodada v84): o zip da máquina vai por HTTP (POST /consultorio/dicom/importar, corpo = o zip), não pelo circuito do Blazor, que não
   carrega 500 MB. O progresso do envio volta à tela por DotNet (Enviando %, Enviado id, EnvioFalhou frase); o processamento depois
   é consultado pela tela. Sem o arquivo, diz o que fazer. */
(function () {
  'use strict';
  window.cdml = window.cdml || {};
  var envios = {};
  window.cdml.dicom = {
    enviar: function (inputId, url, dotnet) {
      var input = document.getElementById(inputId);
      var f = input && input.files && input.files[0];
      if (!f) { dotnet.invokeMethodAsync('EnvioFalhou', 'Escolha o arquivo .zip do exame.'); return null; }
      // O corpo é o próprio zip (application/zip), lido em fluxo pelo servidor; o nome vai no endereço.
      var x = new XMLHttpRequest();
      envios[inputId] = x;
      x.open('POST', url + (url.indexOf('?') >= 0 ? '&' : '?') + 'nome=' + encodeURIComponent(f.name));
      x.setRequestHeader('Content-Type', 'application/zip');
      var ultimo = -1;
      x.upload.onprogress = function (e) {
        if (!e.lengthComputable) return;
        var p = Math.floor(e.loaded * 100 / e.total);
        if (p === 100 || p - ultimo >= 2) { ultimo = p; dotnet.invokeMethodAsync('Enviando', p); }
      };
      x.onload = function () {
        delete envios[inputId];
        var r = {};
        try { r = JSON.parse(x.responseText || '{}'); } catch (e) { r = {}; }
        if ((x.status === 202 || x.status === 200) && r.importacaoId) dotnet.invokeMethodAsync('Enviado', r.importacaoId);
        else dotnet.invokeMethodAsync('EnvioFalhou', r.mensagem || 'O envio foi recusado pelo servidor. Confira se é o .zip do exame e tente de novo.');
      };
      x.onerror = function () { delete envios[inputId]; dotnet.invokeMethodAsync('EnvioFalhou', 'A conexão caiu durante o envio. Tente de novo.'); };
      x.onabort = function () { delete envios[inputId]; };
      x.send(f);
      return { nome: f.name, bytes: f.size };
    },
    cancelar: function (inputId) { var x = envios[inputId]; if (x) x.abort(); }
  };
})();

/* CampoData com calendário (v89): no celular (abaixo de 768) o calendário é uma folha que sobe de baixo; tocar no campo tira o
   teclado (a folha já é o jeito de escolher; quem quer digitar fecha a folha e toca de novo, com o teclado). Alt+↓ põe o foco no
   dia do calendário (o escolhido ou o de hoje). */
(function () {
  'use strict';
  window.cdml = window.cdml || {};
  window.cdml.calendarioNoCelular = function (entrada) {
    if (entrada && window.matchMedia('(max-width: 767px)').matches) entrada.blur();
  };
  /* Aberto perto do pé de um pop-out que rola, o calendário entra inteiro na vista (sem rolar a página por trás). */
  window.cdml.mostrarCalendario = function (id) {
    requestAnimationFrame(function () {
      var cal = document.getElementById(id);
      var painel = cal && cal.closest('.campo-data__painel');
      if (painel && !window.matchMedia('(max-width: 767px)').matches) painel.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    });
  };
  window.cdml.focarDiaDoCalendario = function (id) {
    requestAnimationFrame(function () {
      var cal = document.getElementById(id);
      var dia = cal && cal.querySelector('.calendario__dia[tabindex="0"]');
      if (dia) dia.focus();
    });
  };
})();
