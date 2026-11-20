#!/usr/bin/env python3
"""Regra de 8 do CDML: nada de medida, tempo, curva ou cor escritos fora de tokens.css.

Uso: python3 tools/conferir-grade.py        (roda no CI junto com os outros tools/conferir-*.py)

Confere:
  1. src/CDML.Web/wwwroot/css/tokens.css: espaço, controle, raio, tipografia e traço dentro da escala
     do CLAUDE.md; larguras e alturas em múltiplo de 8; altura de linha em múltiplo de 4; tempos da tabela.
  2. Todo outro CSS da aplicação (wwwroot/css/*.css e os *.razor.css): nenhum número com unidade
     (px, rem, em, pt, ms, s, vw, vh, ch), nenhuma cor (#, rgb, hsl) e nenhuma curva cubic-bezier( escritos
     à mão. Exceção escrita: a linha do @media (o navegador não aceita var() ali), só nos pontos de quebra
     de PONTOS_DE_QUEBRA.
  3. Todo style="" dos .razor: só variável de DADO (porcentagem, número puro ou var()), como
     style="--v: 42%". Estilo escrito na tela é defeito: vai para o componente.
  4. Nenhum <style> dentro de .razor (exceção: <style data-critico> no App.razor, o CSS da primeira pintura).
Sai com código 1 se achar defeito.
"""
import re
import sys
from pathlib import Path

RAIZ = Path(__file__).resolve().parent.parent
WEB = RAIZ / "src" / "CDML.Web"
TOKENS = WEB / "wwwroot" / "css" / "tokens.css"
# 599: celular (folha que sobe de baixo, blazor.md). 800: ALTURA, a janela baixa do notebook de 768 (listas.md: os números
# do topo encolhem o respiro para a lista caber com a paginação à vista).
PONTOS_DE_QUEBRA = {"1679px", "1439px", "1279px", "1151px", "1023px", "767px", "599px", "800px"}  # 1679: margem de 40 a partir de 1680 (rumo v7, grade de largura total); 1023 e 767: tablet e celular (moldura.md)
MEDIDA = re.compile(r"(?<![\w#.-])-?\d*\.?\d+(px|rem|em|pt|ms|s|vw|vh|ch)\b")
COR = re.compile(r"#[0-9a-fA-F]{3,8}\b|\b(rgb|rgba|hsl|hsla)\(|cubic-bezier\(")
ESTILO_DADO = re.compile(r"^\s*(--[a-z0-9-]+:\s*(-?\d+(\.\d+)?%?|var\(--[a-z0-9-]+\)|\d+)\s*;?\s*)+$")
ESCALA = {
    "esp": {4, 8, 16, 24, 32, 40, 48, 64},
    "controle": {24, 32, 40, 48},
    "raio": {4, 8, 16, 24, 999},
    "texto": {12, 14, 16, 20, 24, 32, 40, 48},   # 40/48 só o valor em destaque (CLAUDE.md)
    "traco": {1, 2},
    "icone": {16, 20, 24},                        # v5: ícone de traço em 16/20/24
}
# Medidas de desenho, não de espaço: traço, deslocamento de movimento, anel e barra do gráfico (v5).
LIVRES = {"icone-traco", "graf-linha", "graf-linha-fina", "desloca-entrada", "desloca-lateral",
          "desloca-2", "desloca-8", "tracejado", "rosca-espessura", "rosca-separacao", "barra-8"}
TEMPOS = {0, 40, 120, 160, 200, 320, 800, 1200}
defeitos = []


def sem_comentario(css):
    return re.sub(r"/\*.*?\*/", lambda m: "\n" * m.group(0).count("\n"), css, flags=re.S)


def sem_expressoes(texto):
    """Troca cada expressão Razor (@x.y ou @(…), com parênteses aninhados) por 0: o que conta é a forma do estilo."""
    saida, i = [], 0
    while i < len(texto):
        if texto[i] == "@" and i + 1 < len(texto) and texto[i + 1] == "(":
            nivel, j = 0, i + 1
            while j < len(texto):
                nivel += {"(": 1, ")": -1}.get(texto[j], 0)
                j += 1
                if nivel == 0:
                    break
            saida.append("0")
            i = j
        elif texto[i] == "@":
            m = re.match(r"@[A-Za-z_][\w.]*", texto[i:])
            saida.append("0")
            i += len(m.group(0)) if m else 1
        else:
            saida.append(texto[i])
            i += 1
    return "".join(saida)


def rel(p):
    return p.relative_to(RAIZ).as_posix()


def conferir_css(texto, onde):
    # Marcador de conflito que sobrou de um merge: o navegador junta a linha seguinte num seletor inválido e descarta a regra.
    for n, linha in enumerate(texto.splitlines(), 1):
        if re.match(r"^(<<<<<<<|=======|>>>>>>>)( |$)", linha):
            defeitos.append(f"{onde}:{n}: marcador de conflito de merge: {linha.strip()[:20]}")
    for n, linha in enumerate(sem_comentario(texto).splitlines(), 1):
        if linha.strip().startswith("@media"):
            for m in MEDIDA.finditer(linha):
                if m.group(0) not in PONTOS_DE_QUEBRA:
                    defeitos.append(f"{onde}:{n}: ponto de quebra não previsto: {m.group(0)}")
            continue
        for m in MEDIDA.finditer(linha):
            defeitos.append(f"{onde}:{n}: medida/tempo fora dos tokens: {m.group(0)} | {linha.strip()[:100]}")
        for m in COR.finditer(linha):
            defeitos.append(f"{onde}:{n}: cor/curva fora dos tokens: {m.group(0)} | {linha.strip()[:100]}")


def conferir_tokens():
    css = sem_comentario(TOKENS.read_text(encoding="utf-8"))
    for nome, valor in re.findall(r"--([a-z0-9-]+):\s*(\d+(?:\.\d+)?)px\s*;", css):
        v = float(valor)
        pre = nome.split("-")[0]
        if nome in LIVRES or pre == "graf":
            continue
        if pre in ESCALA:
            if v not in ESCALA[pre]:
                defeitos.append(f"tokens.css: --{nome}: {valor}px fora da escala {sorted(ESCALA[pre])}")
            suf = nome.split("-")[-1]
            if suf.isdigit() and int(suf) != v:
                defeitos.append(f"tokens.css: --{nome} diz {suf} mas vale {valor}px")
        elif pre == "linha":
            if v % 4:
                defeitos.append(f"tokens.css: --{nome}: altura de linha {valor}px não é múltiplo de 4")
        elif pre in ("larg", "alt"):
            if v % 8:
                defeitos.append(f"tokens.css: --{nome}: {valor}px não é múltiplo de 8")
        else:
            defeitos.append(f"tokens.css: --{nome}: {valor}px sem regra de escala")
    for nome, valor in re.findall(r"--(mov-[a-z]+):\s*(\d+)ms", css):
        if int(valor) not in TEMPOS:
            defeitos.append(f"tokens.css: --{nome}: {valor}ms fora da tabela de tempos {sorted(TEMPOS)}")


def main():
    if not TOKENS.exists():
        print("DEFEITO tokens.css não encontrado em", rel(TOKENS))
        return 1
    conferir_tokens()
    n = 1
    for css in sorted((WEB / "wwwroot" / "css").glob("*.css")):
        if css != TOKENS:
            n += 1
            conferir_css(css.read_text(encoding="utf-8"), rel(css))
    for css in sorted(WEB.rglob("*.razor.css")):
        if "/bin/" in css.as_posix() or "/obj/" in css.as_posix():
            continue
        n += 1
        conferir_css(css.read_text(encoding="utf-8"), rel(css))
    for razor in sorted(WEB.rglob("*.razor")):
        if "/bin/" in razor.as_posix() or "/obj/" in razor.as_posix():
            continue
        n += 1
        t = razor.read_text(encoding="utf-8")
        # Exceção única: o CSS crítico da primeira pintura no <head> do App.razor (<style data-critico>, D015/D019 do dossiê).
        if re.search(r"<style[\s>]", t) and not (razor.name == "App.razor" and not re.search(r"<style(?![^>]*data-critico)[\s>]", t)):
            defeitos.append(f"{rel(razor)}: <style> dentro da tela; o estilo mora em componentes.css")
        for m in re.finditer(r'\sstyle="([^"]*)"', t):
            valor = sem_expressoes(m.group(1))
            if not ESTILO_DADO.match(valor):
                defeitos.append(f'{rel(razor)}:{t[: m.start()].count(chr(10)) + 1}: estilo escrito na tela: style="{m.group(1)[:70]}"')
    for d in defeitos:
        print("DEFEITO", d)
    print(f"\n{n} arquivo(s) conferido(s):", "nenhuma medida, tempo, curva ou cor fora dos tokens" if not defeitos else f"{len(defeitos)} defeito(s)")
    return 1 if defeitos else 0


if __name__ == "__main__":
    sys.exit(main())
