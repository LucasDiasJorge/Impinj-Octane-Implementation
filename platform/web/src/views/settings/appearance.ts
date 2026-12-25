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
  opendyslexic: "OpenDyslexic (padrão)",
  atkinson: "Atkinson Hyperlegible",
  lexend: "Lexend",
  literata: "Literata",
  system: "Fonte do sistema",
};

const DEFAULT_ACCENT = "#0078d4";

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
    const color = h("input", { type: "color", oninput: () => applyAccent(color.value) });
    color.value = accent;

    replace(holder, [panel("Aparência", "Vale na hora, só neste navegador.", [],
      h("div", { class: "field-grid" },
        field({ label: "Tema" }, select<Theme>((saved("theme") as Theme | null) ?? "dark", THEMES, value => applyTheme(value))),
        field({ label: "Fonte", hint: "A OpenDyslexic foi desenhada para facilitar a leitura com dislexia." },
          select<Font>((root.dataset["font"] as Font | undefined) ?? "opendyslexic", FONTS.map(font => ({ value: font, label: FONT_NAMES[font] })), value => applyFont(value))),
        field({ label: "Cor de destaque" }, h("div", { class: "row" }, color,
          button("Voltar ao azul", () => { applyAccent(null); draw(); }, { class: "btn btn-ghost btn-sm" })))),
      check("Fundo translúcido, com um toque da cor de destaque", root.dataset["backdrop"] === "mica", checked => applyBackdrop(checked)))]);
  };

  draw();
  return holder;
}
