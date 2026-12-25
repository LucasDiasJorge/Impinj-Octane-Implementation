// Sinapse UI — runtime mínimo, sem dependências (ES module). O que você importa nas telas sai daqui:
// template HTML seguro e ícones (core.ts), tema/fonte/cor de destaque, avisos (toast), diálogos, paleta Ctrl+K,
// roteador por hash, casca do app (barra lateral recolhível) e a cena animada das aulas (scene.ts).
//
//   <script src="assets/theme-boot.js"></script>      ← no <head>, antes do CSS pintar (evita piscar no tema errado)
//   <script type="module"> import { html, toast, … } from './assets/sinapse.js'; </script>
import { $, $$, ICONS, SafeHtml, html, icon, need, normalizeText } from './core.js';
export * from './core.js';
export { STAGE, createScene } from './scene.js';
const KEY = { theme: 'sinapse:theme', font: 'sinapse:font', accent: 'sinapse:accent', backdrop: 'sinapse:backdrop' };
const store = {
    get: (k) => { try {
        return localStorage.getItem(k);
    }
    catch {
        return null;
    } },
    set: (k, v) => { try {
        localStorage.setItem(k, v);
    }
    catch { /* sem localStorage: vale só até recarregar */ } },
    del: (k) => { try {
        localStorage.removeItem(k);
    }
    catch { /* idem */ } },
};
/** 'dark' | 'light' | 'sepia' | 'system'. save: false aplica só nesta abertura (sem lembrar). A sépia é o claro com data-tone="sepia". */
export function applyTheme(theme = 'dark', { save = true } = {}) {
    const resolved = theme === 'system' ? (matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark') : theme;
    const root = document.documentElement;
    root.dataset.theme = resolved === 'light' || resolved === 'sepia' ? 'light' : 'dark';
    if (resolved === 'sepia')
        root.dataset.tone = 'sepia';
    else
        delete root.dataset.tone;
    if (save)
        store.set(KEY.theme, theme);
    const accent = store.get(KEY.accent);
    if (accent)
        applyAccent(JSON.parse(accent).base, { save: false });
}
/** As fontes do kit: 'opendyslexic' (padrão), 'atkinson' (Atkinson Hyperlegible), 'lexend', 'literata' (serifada) e 'system'. */
export const FONTS = ['opendyslexic', 'atkinson', 'lexend', 'literata', 'system'];
export const fontOf = (font) => FONTS.find((f) => f === font) ?? 'opendyslexic';
export function applyFont(font = 'opendyslexic') {
    document.documentElement.dataset.font = fontOf(font);
    store.set(KEY.font, fontOf(font));
}
/** true liga o fundo translúcido (degradê da cor de destaque sob uma camada do tema). */
export function applyBackdrop(on = true) {
    if (on)
        document.documentElement.dataset.backdrop = 'mica';
    else
        delete document.documentElement.dataset.backdrop;
    store.set(KEY.backdrop, on ? 'mica' : 'solid');
}
const hexOk = (v) => /^#[0-9a-f]{6}$/i.test(String(v));
const channels = (hex) => [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
const toHex = (rgb) => `#${rgb.map((c) => Math.round(c).toString(16).padStart(2, '0')).join('')}`;
const luminance = (hex) => {
    const [r, g, b] = channels(hex).map((c) => { c /= 255; return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4; });
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
};
/** Contraste WCAG entre duas cores #rrggbb (1 a 21). */
export const contrast = (a, b) => { const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x); return (hi + 0.05) / (lo + 0.05); };
const mix = (a, b, t) => toHex(channels(a).map((c, i) => c + (channels(b)[i] - c) * t));
/** Paleta de 7 tons (do mais claro ao mais escuro) a partir de uma cor: a escolhida fica no meio (índice 3). */
export const paletteFrom = (accent) => [0.6, 0.4, 0.2].map((t) => mix(accent, '#ffffff', t)).concat(accent, [0.15, 0.4, 0.65].map((t) => mix(accent, '#000000', t)));
/** Variáveis CSS do destaque para um tema: --accent preenche, --accent-ink é o tom legível como TEXTO (4,5:1 com o fundo). */
export function accentVars(base, mode) {
    const palette = paletteFrom(base);
    const dark = mode === 'dark';
    const bg = dark ? '#1c1c1e' : mode === 'sepia' ? '#f2e8d0' : '#ffffff';
    const toward = dark ? -1 : 1;
    let fill = 3;
    while (dark && fill > 0 && contrast(palette[fill], bg) < 2.5)
        fill--;
    let ink = 3;
    while (contrast(palette[ink], bg) < 4.5 && palette[ink + toward])
        ink += toward;
    const white = contrast('#ffffff', palette[fill]);
    return {
        '--accent': palette[fill],
        '--accent-strong': palette[fill + toward] ?? palette[fill],
        '--accent-ink': palette[ink],
        '--accent-2': dark ? palette[1] : palette[5],
        '--on-accent': white >= 4.5 || white >= contrast('#000000', palette[fill]) ? '#ffffff' : '#000000',
    };
}
/** Troca a cor de destaque (#rrggbb); null volta ao azul padrão. Recalcula os tons para os dois temas. */
export function applyAccent(base, { save = true } = {}) {
    const root = document.documentElement;
    const names = ['--accent', '--accent-strong', '--accent-ink', '--accent-2', '--on-accent'];
    if (!hexOk(base)) {
        names.forEach((n) => root.style.removeProperty(n));
        if (save)
            store.del(KEY.accent);
        return;
    }
    const mode = root.dataset.tone === 'sepia' ? 'sepia' : root.dataset.theme === 'light' ? 'light' : 'dark';
    for (const [name, value] of Object.entries(accentVars(base.toLowerCase(), mode)))
        root.style.setProperty(name, value);
    if (save)
        store.set(KEY.accent, JSON.stringify({ base: base.toLowerCase(), vars: { dark: accentVars(base.toLowerCase(), 'dark'), light: accentVars(base.toLowerCase(), 'light'), sepia: accentVars(base.toLowerCase(), 'sepia') } }));
}
/** Aplica o que ficou guardado (ou os padrões). Chame uma vez ao abrir. ?theme=light|sepia e ?font=atkinson|lexend|literata|system valem só para a abertura. */
export function initAppearance({ theme = 'dark' } = {}) {
    const query = new URLSearchParams(location.search);
    const asked = query.get('theme');
    if (asked)
        applyTheme(asked, { save: false });
    else
        applyTheme(store.get(KEY.theme) || theme);
    if (query.get('font'))
        document.documentElement.dataset.font = fontOf(query.get('font'));
    else
        applyFont(store.get(KEY.font) || 'opendyslexic');
    if (store.get(KEY.backdrop) === 'mica')
        applyBackdrop(true);
}
/* ---------- avisos (toast) ---------- */
function ensure(id, tag, className = '') {
    const found = document.getElementById(id);
    if (found)
        return found;
    const node = document.createElement(tag);
    node.id = id;
    if (className)
        node.className = className;
    document.body.append(node);
    return node;
}
/** toast('Salvo', { type: 'ok' | 'error' | 'info', action: { label, onClick }, timeout: 4500 }). */
export function toast(message, { type = 'info', action = null, actions = null, timeout = 4500 } = {}) {
    const box = ensure('toasts', 'div', 'toasts');
    box.setAttribute('aria-live', 'polite');
    const el = document.createElement('div');
    el.className = `toast toast-${type}`;
    const text = document.createElement('span');
    text.className = 'grow';
    text.textContent = message;
    el.append(text);
    for (const each of [...(actions || []), ...(action ? [action] : [])]) {
        const b = document.createElement('button');
        b.type = 'button';
        b.className = 'btn btn-sm';
        b.textContent = each.label;
        b.addEventListener('click', () => { el.remove(); each.onClick?.(); });
        el.append(b);
    }
    const close = document.createElement('button');
    close.type = 'button';
    close.className = 'icon-btn';
    close.textContent = '×';
    close.title = 'Fechar';
    close.addEventListener('click', () => el.remove());
    el.append(close);
    box.append(el);
    if (timeout)
        setTimeout(() => el.remove(), timeout);
    return el;
}
let activeDialog = null;
/**
 * openDialog({ title, body, actions: [{ label, value, primary, danger, collect(dialog) }], wide, onOpen }) → Promise.
 * Resolve com o value (ou o retorno de collect) da ação clicada; null ao fechar/cancelar. Um diálogo novo cancela o aberto.
 */
export function openDialog({ title = '', body = '', actions = [{ label: 'Fechar', value: null }], wide = false, onOpen } = {}) {
    const dialog = ensure('dialog', 'dialog', 'dialog');
    if (activeDialog) {
        dialog.removeEventListener('close', activeDialog.onClose);
        activeDialog.resolve(null);
        activeDialog = null;
    }
    if (dialog.open)
        dialog.close('__close');
    return new Promise((resolve) => {
        dialog.className = `dialog${wide ? ' dialog-wide' : ''}`;
        dialog.innerHTML = String(html `
      <form method="dialog" class="dialog-form">
        <header class="dialog-head"><h2>${title}</h2><button class="icon-btn" type="button" data-close title="Fechar">×</button></header>
        <div class="dialog-body">${body}</div>
        <footer class="dialog-foot">
          ${actions.map((a, i) => html `<button class="btn${a.primary ? ' btn-primary' : ''}${a.danger ? ' btn-danger' : ''}" type="submit" value="${String(i)}">${a.label}</button>`)}
        </footer>
      </form>`);
        need('[data-close]', dialog).addEventListener('click', () => dialog.close('__close'));
        dialog.onkeydown = (e) => {
            if (e.key === 'Enter' && e.target instanceof HTMLInputElement && e.target.type !== 'checkbox') {
                e.preventDefault();
                $('.dialog-foot .btn-primary', dialog)?.click();
            }
        };
        const onClose = () => {
            if (dialog.open)
                return;
            dialog.removeEventListener('close', onClose);
            activeDialog = null;
            const action = /^\d+$/.test(dialog.returnValue) ? actions[Number(dialog.returnValue)] : null;
            resolve(action ? (action.collect ? action.collect(dialog) : action.value ?? null) : null);
        };
        activeDialog = { resolve, onClose };
        dialog.addEventListener('close', onClose);
        dialog.returnValue = '';
        dialog.showModal();
        onOpen?.(dialog);
    });
}
export async function confirmDialog(message, { title = 'Confirmar', okLabel = 'Confirmar', danger = false } = {}) {
    const result = await openDialog({
        title,
        body: html `<p class="dialog-text">${message}</p>`,
        actions: [{ label: 'Cancelar', value: false }, { label: okLabel, value: true, primary: !danger, danger }],
    });
    return result === true;
}
export function promptDialog({ title, label = '', value = '', placeholder = '', multiline = false, okLabel = 'OK', hint = '' }) {
    const inputOf = (dialog) => need('#dlg-input', dialog);
    return openDialog({
        title,
        body: html `
      ${label ? html `<label class="field-label" for="dlg-input">${label}</label>` : ''}
      ${multiline ? html `<textarea id="dlg-input" rows="8" placeholder="${placeholder}">${value}</textarea>` : html `<input id="dlg-input" type="text" value="${value}" placeholder="${placeholder}" />`}
      ${hint ? html `<p class="small muted">${hint}</p>` : ''}`,
        actions: [{ label: 'Cancelar', value: null }, { label: okLabel, primary: true, collect: (d) => inputOf(d).value }],
        onOpen: (d) => { const i = inputOf(d); i.focus(); if (!multiline)
            i.select(); },
    });
}
/**
 * openPalette({ commands: [{ label, icon?: 'home' | '📌', hint?, sub?, keywords?, group?, run() }], placeholder }).
 * ↑ ↓ navegam, Enter executa, Esc fecha. Filtra sem acento e sem diferenciar maiúsculas.
 */
export function openPalette({ commands = [], placeholder = 'Buscar telas e ações…' } = {}) {
    if (document.querySelector('.palette'))
        return;
    const root = document.createElement('div');
    root.className = 'palette';
    root.innerHTML = String(html `
    <div class="palette-box" role="dialog" aria-label="Busca rápida">
      <div class="palette-search">${icon('search')}<input type="text" placeholder="${placeholder}" aria-label="Buscar" autocomplete="off" /></div>
      <div class="palette-list" role="listbox"></div>
      <div class="palette-foot"><span><kbd>↑</kbd> <kbd>↓</kbd> navegar</span><span><kbd>Enter</kbd> abrir</span><span><kbd>Esc</kbd> fechar</span></div>
    </div>`);
    document.body.append(root);
    const input = need('input', root);
    const list = need('.palette-list', root);
    let shown = [];
    let index = 0;
    const close = () => { root.remove(); document.removeEventListener('keydown', onKey, true); };
    const run = (command) => { close(); command?.run?.(); };
    const draw = () => {
        const words = normalizeText(input.value).split(/\s+/).filter(Boolean);
        shown = commands.filter((c) => words.every((w) => normalizeText(`${c.label} ${c.hint || ''} ${c.sub || ''} ${c.keywords || ''} ${c.group || ''}`).includes(w)));
        index = Math.min(index, Math.max(0, shown.length - 1));
        let lastGroup = '';
        list.innerHTML = shown.length
            ? String(html `${shown.map((c, i) => {
                const header = c.group && c.group !== lastGroup ? html `<div class="palette-group">${c.group}</div>` : '';
                lastGroup = c.group || lastGroup;
                const glyph = c.icon && c.icon in ICONS ? icon(c.icon) : c.icon || '';
                return html `${header}<button type="button" class="palette-item${i === index ? ' is-on' : ''}" role="option" data-i="${String(i)}"><span class="palette-icon">${glyph}</span><span class="palette-label">${c.label}${c.sub ? html `<small class="palette-sub">${c.sub}</small>` : ''}</span>${c.hint ? html `<span class="palette-hint">${c.hint}</span>` : ''}</button>`;
            })}`)
            : '<p class="palette-empty">Nada encontrado.</p>';
        list.querySelector('.is-on')?.scrollIntoView({ block: 'nearest' });
    };
    const onKey = (e) => {
        if (e.key === 'Escape') {
            e.preventDefault();
            close();
        }
        else if (e.key === 'ArrowDown') {
            e.preventDefault();
            index = Math.min(shown.length - 1, index + 1);
            draw();
        }
        else if (e.key === 'ArrowUp') {
            e.preventDefault();
            index = Math.max(0, index - 1);
            draw();
        }
        else if (e.key === 'Enter') {
            e.preventDefault();
            run(shown[index]);
        }
    };
    document.addEventListener('keydown', onKey, true);
    input.addEventListener('input', () => { index = 0; draw(); });
    list.addEventListener('click', (e) => { const b = e.target.closest('[data-i]'); if (b)
        run(shown[Number(b.dataset.i)]); });
    root.addEventListener('mousedown', (e) => { if (e.target === root)
        close(); });
    draw();
    input.focus();
}
/**
 * createRouter(view, { '/painel': (view, params) => …, '/aula/:id': … }, { notFound, onRoute }) → { start(), go(path) }.
 * Marca .is-on no item da barra lateral cujo data-route é o primeiro segmento do caminho.
 */
export function createRouter(view, routes, { notFound = () => { }, onRoute } = {}) {
    const compiled = Object.entries(routes).map(([pattern, render]) => ({
        keys: [...pattern.matchAll(/:(\w+)/g)].map((m) => m[1]),
        regex: new RegExp(`^${pattern.replace(/:(\w+)/g, '([^/]+)')}$`),
        render,
    }));
    const resolve = () => {
        const path = decodeURIComponent((location.hash || '#/').slice(1)) || '/';
        for (const route of compiled) {
            const match = route.regex.exec(path);
            if (!match)
                continue;
            const params = Object.fromEntries(route.keys.map((k, i) => [k, match[i + 1]]));
            for (const a of $$('[data-route]')) {
                const on = a.dataset.route === path.split('/')[1];
                a.classList.toggle('is-on', on);
                // A tela aberta está guardada em "Mais": o grupo abre para mostrar onde você está.
                const more = on ? a.closest('details.nav-more') : null;
                if (more)
                    more.open = true;
            }
            view.scrollTop = 0;
            route.render(view, params);
            onRoute?.(path);
            return;
        }
        notFound(view, path);
    };
    return { start() { addEventListener('hashchange', resolve); resolve(); }, go(path) { location.hash = `#${path}`; } };
}
/* ---------- casca do app ---------- */
/**
 * Liga a barra de título e a barra lateral: Ctrl+\ recolhe a barra (ela aparece por cima ao encostar na borda esquerda),
 * Ctrl+K abre a paleta, Alt+← / Alt+→ voltam e avançam. Espera os ids do templates/app-shell.html.
 */
export function initShell({ commands = [], placeholder } = {}) {
    document.documentElement.classList.add('is-app');
    const layout = need('#layout');
    const sidebarButton = $('#toggle-sidebar');
    const setCollapsed = (collapsed) => {
        layout.classList.toggle('is-collapsed', collapsed);
        layout.classList.remove('is-peek');
        sidebarButton?.classList.toggle('is-on', !collapsed);
        sidebarButton?.setAttribute('aria-pressed', String(!collapsed));
    };
    const palette = () => openPalette({ commands, placeholder });
    // Janela estreita (< 760 px): a barra é sempre uma gaveta; o botão abre e fecha (is-peek) em vez de recolher.
    const narrow = matchMedia('(max-width: 760px)');
    const toggleSidebar = () => (narrow.matches ? layout.classList.toggle('is-peek') : setCollapsed(!layout.classList.contains('is-collapsed')));
    sidebarButton?.addEventListener('click', toggleSidebar);
    $('#sidebar')?.addEventListener('click', (e) => { if (narrow.matches && e.target.closest('a'))
        layout.classList.remove('is-peek'); });
    $('#open-palette')?.addEventListener('click', palette);
    $('#nav-back')?.addEventListener('click', () => history.back());
    $('#nav-forward')?.addEventListener('click', () => history.forward());
    addEventListener('keydown', (e) => {
        if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
            e.preventDefault();
            palette();
        }
        else if ((e.ctrlKey || e.metaKey) && e.key === '\\') {
            e.preventDefault();
            toggleSidebar();
        }
    });
    layout.addEventListener('mousemove', (e) => {
        if (!layout.classList.contains('is-collapsed'))
            return;
        if (e.clientX < 6)
            layout.classList.add('is-peek');
        else if (e.clientX > 260)
            layout.classList.remove('is-peek');
    });
    return { setCollapsed, palette };
}
