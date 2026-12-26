import { applyAccent, applyBackdrop, applyFont, applyTheme, FONTS, type Font, type Theme } from "../../../sinapse/sinapse.js";
import { button, h, panel, replace } from "../../dom.js";
import { check, field, select } from "../../fields.js";

const THEMES: { value: Theme; label: string }[] = [
  { value: "dark", label: "Escuro" },
  { value: "light", label: "Claro" },
  { value: "sepia", label: "Sépia" },
  { value: "system", label: "Seguir o sistema" },
];

const FONT_NAMES: Record<Font, string> = {
  geist: "Geist (padrão)",
  atkinson: "Atkinson Hyperlegible",
  lexend: "Lexend",
  literata: "Literata, com serifa",
  system: "Fonte do sistema",
};

const DEFAULT_ACCENT = "#3a66f5";

/** A primeira é a do painel: escolhê-la volta ao padrão, com o tom próprio de cada tema. */
const ACCENTS = [
  { color: DEFAULT_ACCENT, label: "Cobalto (padrão)" },
  { color: "#0b8f86", label: "Petróleo" },
  { color: "#8b5cf6", label: "Violeta" },
  { color: "#c2417c", label: "Magenta" },
  { color: "#b45f2b", label: "Cobre" },
  { color: "#64748b", label: "Ardósia" },
];

function saved(name: string): string | null {
  try {
    return localStorage.getItem(`sinapse:${name}`);
  } catch {
    return null;
  }
}

/** Vale na hora e fica neste navegador: é gosto de quem usa, não configuração da plataforma. */
export function appearancePanel(): HTMLElement {
  const holder = h("div", {});
  const root = document.documentElement;

  const draw = () => {
    const accent = (JSON.parse(saved("accent") ?? "null") as { base?: string } | null)?.base ?? DEFAULT_ACCENT;
    const custom = !ACCENTS.some(item => item.color === accent);
    const color = h("input", {
      type: "color", title: "Outra cor", "aria-label": "Outra cor", class: custom ? "is-on" : undefined, "data-key": "accent-custom",
      oninput: () => applyAccent(color.value), onchange: draw,
    });
    color.value = accent;

    replace(holder, [
      panel("Tema", "Vale na hora, só neste navegador.", [], themes(), backdrop()),
      panel("Cor de destaque", "Botões, gráficos e links. O tom se ajusta para continuar legível em cada tema.", [],
        h("div", { class: "swatches" }, ...ACCENTS.map((item, index) => button("", () => {
          applyAccent(index === 0 ? null : item.color);
          draw();
        }, {
          class: item.color === accent ? "accent-swatch is-on" : "accent-swatch", style: `--swatch: ${item.color}`,
          title: item.label, "aria-label": item.label, "aria-pressed": String(item.color === accent), "data-key": `accent-${index}`,
        })), color)),
      panel("Fonte", null, [],
        field({ label: "Fonte do painel" }, select<Font>((root.dataset["font"] as Font | undefined) ?? "geist",
          FONTS.map(font => ({ value: font, label: FONT_NAMES[font] })), value => applyFont(value), { class: "font-select" }))),
    ]);
  };

  draw();
  return holder;
}

function backdrop(): HTMLElement {
  return check("Fundo translúcido, com um toque da cor de destaque",
    document.documentElement.dataset["backdrop"] === "mica", checked => applyBackdrop(checked));
}

/** Cada opção é uma miniatura do painel no próprio tema. */
function themes(): HTMLElement {
  const current = (saved("theme") as Theme | null) ?? "dark";
  const group = h("div", { class: "themes", role: "radiogroup", "aria-label": "Tema" });

  for (const { value, label } of THEMES) {
    const input = h("input", {
      type: "radio", name: "theme", value, "data-key": `theme-${value}`,
      onchange: () => applyTheme(value),
    });
    input.checked = value === current;
    group.append(h("label", { class: "theme" }, input,
      h("span", { class: `theme-preview is-${value}`, "aria-hidden": "true" }, h("i", {}), h("i", {}), h("i", {}), h("i", {})),
      h("span", { class: "theme-name" }, label)));
  }
  return group;
}
