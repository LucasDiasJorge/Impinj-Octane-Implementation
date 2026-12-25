// Sinapse UI — a cena animada das aulas: um diagrama SVG com nós, ligações e pedidos (pontinhos) que muda de passo em
// passo, mais as figuras (áreas, células, linha do tempo e gráfico, em figures.ts).
//   createScene(host, { motion }) → { update(scene, { instant }), destroy() }. Formato: reference/scene-and-lessons.md
import { ICONS, escapeHtml } from './core.js';
import { figureItems, fitText, reconcileFigures } from './figures.js';
const NS = 'http://www.w3.org/2000/svg';
export const STAGE = { w: 760, h: 400 }; // as cenas são escritas neste palco…
const VIEW = { w: 900, h: 420 }; // …e desenhadas num mais largo, para sobrar espaço entre os nós
const toView = (x, y) => ({ x: (x * VIEW.w) / STAGE.w, y: y + (VIEW.h - STAGE.h) / 2 });
const NODE = { w: 132, h: 54 };
const MAX_NODE_W = 224;
const TEXT_X = 44;
const TWEEN_MS = 520;
const FADE_MS = 320;
const SCENE_ICONS = {
    user: ICONS.user,
    phone: '<rect x="7" y="3" width="10" height="18" rx="2"/><path d="M11 17.5h2"/>',
    server: '<rect x="4" y="4" width="16" height="7" rx="1.6"/><rect x="4" y="13" width="16" height="7" rx="1.6"/><path d="M8 7.5h.01M8 16.5h.01"/>',
    db: '<ellipse cx="12" cy="6" rx="7" ry="2.6"/><path d="M5 6v12c0 1.4 3.1 2.6 7 2.6s7-1.2 7-2.6V6M5 12c0 1.4 3.1 2.6 7 2.6s7-1.2 7-2.6"/>',
    cache: ICONS.bolt,
    queue: '<rect x="3" y="7" width="4.2" height="10" rx="1"/><rect x="9.9" y="7" width="4.2" height="10" rx="1"/><rect x="16.8" y="7" width="4.2" height="10" rx="1"/>',
    lb: '<circle cx="5" cy="12" r="2.2"/><path d="M7.2 12H11m0 0 7-6m-7 6h8m-8 0 7 6"/><path d="M16 5.5h2.5V8M17 12h2M16 18.5h2.5V16"/>',
    worker: '<circle cx="12" cy="12" r="3"/><path d="M12 3v3M12 18v3M3 12h3M18 12h3M5.6 5.6l2.1 2.1M16.3 16.3l2.1 2.1M5.6 18.4l2.1-2.1M16.3 7.7l2.1-2.1"/>',
    service: '<path d="M12 3 20 7.5v9L12 21l-8-4.5v-9z"/><path d="M12 12 20 7.5M12 12v9M12 12 4 7.5"/>',
    cdn: ICONS.globe,
    table: '<rect x="3.5" y="5" width="17" height="14" rx="1.6"/><path d="M3.5 10h17M3.5 14.5h17M9.5 10v9"/>',
    index: ICONS.graph,
    box: '<rect x="4.5" y="4.5" width="15" height="15" rx="2.5"/>',
    mail: '<rect x="3.5" y="6" width="17" height="12" rx="1.6"/><path d="m4 7 8 6 8-6"/>',
    disk: '<rect x="3.5" y="6" width="17" height="12" rx="2"/><path d="M7 14h.01M10.5 14h6"/>',
};
const TONES = ['accent', 'ok', 'warn', 'danger', 'violet', 'ink'];
const DOWN = '<path class="cs-x" d="M5 5l14 14M19 5 5 19"/>';
const svgEl = (name, attrs = {}) => { const n = document.createElementNS(NS, name); for (const [k, v] of Object.entries(attrs))
    n.setAttribute(k, v); return n; };
const ease = (t) => (t < 0.5 ? 4 * t * t * t : 1 - (-2 * t + 2) ** 3 / 2);
const lerp = (a, b, t) => a + (b - a) * t;
let sceneCount = 0;
function edgePoint(node, dx, dy, gap = 5) {
    const hw = node.w / 2 + gap, hh = node.h / 2 + gap;
    const t = Math.min(dx ? hw / Math.abs(dx) : Infinity, dy ? hh / Math.abs(dy) : Infinity);
    return { x: node.x + dx * t, y: node.y + dy * t };
}
function linkGeometry(a, b, bend = 0) {
    const dx = b.x - a.x, dy = b.y - a.y, len = Math.hypot(dx, dy) || 1;
    const control = { x: (a.x + b.x) / 2 + (dy / len) * bend, y: (a.y + b.y) / 2 - (dx / len) * bend };
    const s = edgePoint(a, control.x - a.x, control.y - a.y);
    const e = edgePoint(b, control.x - b.x, control.y - b.y);
    if (!bend)
        return { d: `M${s.x.toFixed(1)} ${s.y.toFixed(1)}L${e.x.toFixed(1)} ${e.y.toFixed(1)}`, mid: { x: (s.x + e.x) / 2, y: (s.y + e.y) / 2 } };
    const mid = { x: 0.25 * s.x + 0.5 * control.x + 0.25 * e.x, y: 0.25 * s.y + 0.5 * control.y + 0.25 * e.y };
    return { d: `M${s.x.toFixed(1)} ${s.y.toFixed(1)}Q${control.x.toFixed(1)} ${control.y.toFixed(1)} ${e.x.toFixed(1)} ${e.y.toFixed(1)}`, mid };
}
const nodeClass = (n) => ['cs-node', `kind-${n.kind}`, n.tone && `tone-${n.tone}`, n.down && 'is-down', n.dim && 'is-dim', n.hot && 'is-hot'].filter(Boolean).join(' ');
function nodeInner(node, w, h) {
    const load = Math.max(0, Math.min(1, Number(node.load) || 0));
    const labelY = node.sub ? h / 2 - 3 : h / 2 + 4;
    const loadTone = load >= 0.9 ? 'danger' : load >= 0.7 ? 'warn' : 'ok';
    return `
    ${node.hot ? `<rect class="cs-hot-ring" x="-4" y="-4" width="${w + 8}" height="${h + 8}" rx="15"/>` : ''}
    <rect class="cs-box" width="${w}" height="${h}" rx="12"/>
    <g class="cs-icon" transform="translate(12 ${h / 2 - 12})">${SCENE_ICONS[node.kind] || SCENE_ICONS.box}${node.down ? DOWN : ''}</g>
    <text class="cs-label" x="${TEXT_X}" y="${labelY}">${escapeHtml(node.label || '')}</text>
    ${node.sub ? `<text class="cs-sub" x="${TEXT_X}" y="${h / 2 + 13}">${escapeHtml(node.sub)}</text>` : ''}
    ${'load' in node ? `<rect class="cs-load-bg" x="12" y="${h - 7}" width="${w - 24}" height="3" rx="1.5"/><rect class="cs-load tone-${loadTone}" x="12" y="${h - 7}" width="${((w - 24) * load).toFixed(1)}" height="3" rx="1.5"/>` : ''}
    ${node.badge ? `<g class="cs-badge" transform="translate(${w - 6} -9)"><rect height="18" rx="9"/><text y="12.5">${escapeHtml(node.badge)}</text></g>` : ''}`;
}
function fitNode(state) {
    const measure = () => [...state.group.querySelectorAll('.cs-label, .cs-sub')].map((text) => ({ text, width: text.getComputedTextLength() }));
    const need = Math.ceil(Math.max(0, ...measure().map((m) => m.width))) + TEXT_X + 14;
    const w = Math.max(state.baseW, Math.min(MAX_NODE_W, need));
    if (w !== state.w) {
        state.w = w;
        state.group.innerHTML = nodeInner(state.data, w, state.h);
    }
    const room = w - TEXT_X - 12;
    for (const { text, width } of measure())
        if (width > room) {
            text.setAttribute('textLength', String(room));
            text.setAttribute('lengthAdjust', 'spacingAndGlyphs');
        }
    const badge = state.group.querySelector('.cs-badge');
    if (badge) {
        const t = badge.querySelector('text');
        const pill = badge.querySelector('rect');
        const bw = Math.ceil(t.getComputedTextLength()) + 16;
        pill.setAttribute('x', String(-bw));
        pill.setAttribute('width', String(bw));
        t.setAttribute('x', String(-bw + 8));
    }
}
/** Cria o palco dentro de host. Entre um update e outro, o que tem o mesmo id desliza, o novo aparece e o que saiu some. */
export function createScene(host, { motion = true, label = '' } = {}) {
    const prefix = `cs${++sceneCount}`;
    const svg = svgEl('svg', { class: 'cs-svg', viewBox: `0 0 ${VIEW.w} ${VIEW.h}`, role: 'img', 'aria-label': label });
    const marker = (id, cls) => `<marker id="${prefix}-${id}" viewBox="0 0 10 10" refX="8" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M0 1 9 5 0 9z" class="${cls}"/></marker>`;
    svg.innerHTML = `<defs>${marker('arrow', 'cs-arrow')}${marker('axis', 'cs-arrow is-axis')}${TONES.map((tone) => marker(`m-${tone}`, `cs-arrow tone-${tone}`)).join('')}</defs>`;
    const figures = { back: svgEl('g', { class: 'cs-fig is-back' }), mid: svgEl('g', { class: 'cs-fig is-mid' }), top: svgEl('g', { class: 'cs-fig is-top' }) };
    const figureView = { w: VIEW.w, h: VIEW.h, sx: VIEW.w / STAGE.w, toView };
    const linksLayer = svgEl('g', { class: 'cs-links' });
    const flowsLayer = svgEl('g', { class: 'cs-flows' });
    const nodesLayer = svgEl('g', { class: 'cs-nodes' });
    const labelsLayer = svgEl('g', { class: 'cs-link-labels' });
    svg.append(figures.back, linksLayer, flowsLayer, figures.mid, nodesLayer, labelsLayer, figures.top);
    host.replaceChildren(svg);
    const nodes = new Map();
    const links = new Map();
    let frame = 0;
    const timers = new Set();
    const later = (fn, ms) => { const t = setTimeout(() => { timers.delete(t); fn(); }, ms); timers.add(t); };
    const place = (s) => s.group.setAttribute('transform', `translate(${(s.x - s.w / 2).toFixed(1)} ${(s.y - s.h / 2).toFixed(1)})`);
    const drawLinks = () => {
        for (const s of links.values()) {
            const a = nodes.get(s.data.from), b = nodes.get(s.data.to);
            if (!a || !b)
                continue;
            const g = linkGeometry(a, b, s.data.bend || 0);
            s.path.setAttribute('d', g.d);
            if (s.label) {
                s.label.setAttribute('x', g.mid.x.toFixed(1));
                s.label.setAttribute('y', (g.mid.y - 7).toFixed(1));
            }
        }
    };
    const fadeOut = (n) => { n.classList.add('is-leaving'); later(() => n.remove(), FADE_MS); };
    const fadeIn = (n) => { n.classList.add('is-entering'); requestAnimationFrame(() => requestAnimationFrame(() => n.classList.remove('is-entering'))); };
    function update(scene, { instant = false } = {}) {
        const animate = motion && !instant;
        cancelAnimationFrame(frame);
        // Figuras (áreas, células, linha do tempo, gráfico): sem animação, as transições de CSS ficam desligadas.
        svg.classList.toggle('is-instant', !animate);
        reconcileFigures(figures, figureItems(scene, figureView, prefix), { animate, fadeOut });
        if (!animate) {
            svg.getBoundingClientRect();
            if (motion)
                requestAnimationFrame(() => svg.classList.remove('is-instant'));
        }
        const wanted = scene.nodes || {};
        for (const [id, s] of nodes)
            if (!wanted[id]) {
                nodes.delete(id);
                fadeOut(s.group);
            }
        for (const [id, data] of Object.entries(wanted)) {
            const w = data.w || NODE.w, h = data.h || NODE.h, at = toView(data.x, data.y);
            let s = nodes.get(id);
            if (!s) {
                const group = svgEl('g', { 'data-id': id });
                nodesLayer.append(group);
                s = { group, x: at.x, y: at.y, w, h, baseW: w, data, from: at, to: at };
                nodes.set(id, s);
                if (animate)
                    fadeIn(group);
            }
            s.from = { x: s.x, y: s.y };
            s.to = at;
            s.data = data;
            s.baseW = w;
            s.w = w;
            s.h = h;
            s.group.setAttribute('class', nodeClass(data));
            s.group.innerHTML = nodeInner(data, w, h);
            fitNode(s);
            place(s);
        }
        const wantedLinks = scene.links || {};
        const flowing = new Map();
        for (const f of scene.flows || [])
            flowing.set(f.link, { ...(flowing.get(f.link) || {}), [f.back ? 'back' : 'ahead']: true });
        for (const [id, s] of links) {
            const next = wantedLinks[id];
            if (next && next.from === s.data.from && next.to === s.data.to)
                continue;
            links.delete(id);
            fadeOut(s.path);
            if (s.label)
                fadeOut(s.label);
        }
        for (const [id, data] of Object.entries(wantedLinks)) {
            let s = links.get(id);
            if (!s) {
                const path = svgEl('path', { id: `${prefix}-l-${id}` });
                linksLayer.append(path);
                s = { path, label: null, data };
                links.set(id, s);
                if (animate)
                    fadeIn(path);
            }
            s.data = data;
            s.path.setAttribute('class', ['cs-link', data.style && `is-${data.style}`].filter(Boolean).join(' '));
            const arrows = !motion ? flowing.get(id) : null;
            if (arrows?.ahead)
                s.path.setAttribute('marker-end', `url(#${prefix}-arrow)`);
            else
                s.path.removeAttribute('marker-end');
            if (arrows?.back)
                s.path.setAttribute('marker-start', `url(#${prefix}-arrow)`);
            else
                s.path.removeAttribute('marker-start');
            if (data.label) {
                if (!s.label) {
                    s.label = svgEl('text', { class: 'cs-link-label' });
                    labelsLayer.append(s.label);
                }
                s.label.textContent = data.label;
            }
            else if (s.label) {
                s.label.remove();
                s.label = null;
            }
        }
        flowsLayer.replaceChildren();
        if (motion) {
            for (const flow of scene.flows || []) {
                if (!wantedLinks[flow.link])
                    continue;
                const count = Math.max(1, Math.min(12, flow.n || 2));
                const dur = flow.dur || 1.8;
                for (let i = 0; i < count; i++) {
                    const dot = svgEl('circle', { r: '4', class: `cs-dot tone-${flow.tone || 'accent'}` });
                    const move = svgEl('animateMotion', { dur: `${dur}s`, repeatCount: 'indefinite', begin: `${(-(i * dur) / count).toFixed(2)}s`, calcMode: 'linear', ...(flow.back ? { keyPoints: '1;0', keyTimes: '0;1' } : {}) });
                    move.append(svgEl('mpath', { href: `#${prefix}-l-${flow.link}` }));
                    dot.append(move);
                    flowsLayer.append(dot);
                }
            }
        }
        const moving = [...nodes.values()].filter((s) => s.from.x !== s.to.x || s.from.y !== s.to.y);
        if (!animate || !moving.length) {
            for (const s of nodes.values())
                Object.assign(s, s.to);
            for (const s of nodes.values())
                place(s);
            drawLinks();
            return;
        }
        const start = performance.now();
        const tick = (now) => {
            const t = ease(Math.min(1, (now - start) / TWEEN_MS));
            for (const s of moving) {
                s.x = lerp(s.from.x, s.to.x, t);
                s.y = lerp(s.from.y, s.to.y, t);
                place(s);
            }
            drawLinks();
            if (t < 1)
                frame = requestAnimationFrame(tick);
        };
        drawLinks();
        frame = requestAnimationFrame(tick);
    }
    // A fonte (OpenDyslexic é larga) pode terminar de carregar depois do primeiro desenho: mede tudo de novo.
    const refit = () => { for (const s of nodes.values()) {
        s.w = s.baseW;
        s.group.innerHTML = nodeInner(s.data, s.w, s.h);
        fitNode(s);
        place(s);
    } drawLinks(); for (const text of svg.querySelectorAll('.cs-fig text[data-fit]'))
        fitText(text); };
    document.fonts?.ready.then(() => svg.isConnected && refit());
    document.fonts?.addEventListener('loadingdone', refit);
    return {
        update,
        destroy() { cancelAnimationFrame(frame); for (const t of timers)
            clearTimeout(t); document.fonts?.removeEventListener('loadingdone', refit); svg.remove(); },
    };
}
