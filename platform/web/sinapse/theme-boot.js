"use strict";
// Sinapse UI — roda ANTES do primeiro desenho (script clássico, no <head>, depois dos <link> de CSS ou antes deles).
// Aplica o tema, a fonte, a cor de destaque e o fundo da última abertura, para a tela não piscar no padrão
// enquanto o módulo sinapse.js carrega. Quem decide de verdade é o sinapse.js (applyTheme, applyAccent…).
// Sem import nem export: o navegador o carrega como <script> comum, então ele não pode ser um módulo.
(function () {
    const root = document.documentElement;
    try {
        // ?theme=light|dark|sepia|system e ?font=atkinson|lexend|literata|system valem só para esta abertura (úteis para pré-visualizar e fotografar telas).
        const query = new URLSearchParams(location.search);
        let theme = query.get('theme') || localStorage.getItem('sinapse:theme');
        if (theme === 'system')
            theme = matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark';
        const mode = theme === 'light' || theme === 'sepia' ? 'light' : 'dark';
        root.dataset.theme = mode;
        if (theme === 'sepia')
            root.dataset.tone = 'sepia';
        const font = query.get('font') || localStorage.getItem('sinapse:font') || '';
        root.dataset.font = ['atkinson', 'lexend', 'literata', 'system'].includes(font) ? font : 'opendyslexic';
        if (localStorage.getItem('sinapse:backdrop') === 'mica')
            root.dataset.backdrop = 'mica';
        const accent = JSON.parse(localStorage.getItem('sinapse:accent') || 'null');
        const vars = accent?.vars?.[theme === 'sepia' ? 'sepia' : mode];
        for (const [name, value] of Object.entries(vars ?? {}))
            root.style.setProperty(name, value);
    }
    catch {
        // Primeira abertura (ou sem localStorage): ficam os padrões do CSS — escuro, OpenDyslexic, azul.
        root.dataset.theme ||= 'dark';
        root.dataset.font ||= 'opendyslexic';
    }
})();
