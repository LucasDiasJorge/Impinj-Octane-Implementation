import { need, normalizeText } from "../../sinapse/sinapse.js";
import { api } from "../api.js";
import { signal } from "../charts.js";
import { button, empty, h, loading, mount, pageHead, pills, searchBox, table } from "../dom.js";
import { count, decibels, percent, plural, since } from "../format.js";
import { LIVE_INTERVAL, type Live } from "../screen.js";
import type { TagView } from "../types.js";
import { describeItem, epcLink } from "./tag-dialog.js";

const PAGE = 100;

let query = "";
let zone = "";

/** A próxima abertura da tela já vem com esta zona escolhida. */
export function openZone(name: string): void {
  query = "";
  zone = name;
}

export function tagsScreen(view: HTMLElement): Live {
  let tags: TagView[] = [];
  let limit = PAGE;

  const lead = h("span", {}, "Carregando…");
  const zones = h("div", { class: "toolbar-row" });
  const list = h("div", {}, loading());
  const search = searchBox("Buscar por EPC, GTIN ou zona", "Buscar tag", query, value => {
    query = value;
    limit = PAGE;
    draw();
  });

  view.append(h("div", { class: "page" },
    pageHead("Tags presentes", lead),
    h("div", { class: "toolbar" }, h("div", { class: "toolbar-row" }, search), zones),
    list));

  const clear = () => {
    query = "";
    zone = "";
    need<HTMLInputElement>("input", search).value = "";
    draw();
  };

  const draw = () => {
    const byZone = Map.groupBy(tags, tag => tag.presence.zone);
    const names = [...byZone.keys()].sort((left, right) => left.localeCompare(right));
    if (zone && !byZone.has(zone)) {
      zone = "";
    }

    lead.textContent = tags.length === 0 ? "Ninguém no campo agora"
      : `${plural(tags.length, "tag", "tags")} em ${plural(names.length, "zona", "zonas")}`;

    mount(zones, [zone, names.map(name => [name, byZone.get(name)?.length])], () => names.length < 2 ? [] : [
      pills("Zona", [
        { value: "", label: "Todas", count: count(tags.length) },
        ...names.map(name => ({ value: name, label: name, count: count(byZone.get(name)?.length ?? 0) })),
      ], zone, value => {
        zone = value;
        limit = PAGE;
        draw();
      }),
    ]);

    const matches = tags.filter(tag => (!zone || tag.presence.zone === zone) && matchesQuery(tag));
    renderList(matches);
  };

  const renderList = (matches: TagView[]) => {
    const visible = matches.slice(0, limit);
    const now = new Date().toISOString();

    mount(list, [visible, matches.length, query, zone], () => {
      if (tags.length === 0) {
        return [empty("tag", "Nenhuma tag presente", "Elas aparecem aqui assim que a plataforma confirma a presença.",
          h("a", { class: "btn", href: "#/eventos" }, "Ver os últimos eventos"))];
      }
      if (matches.length === 0) {
        return [empty("search", `Nada com “${query.trim()}”`, "Tente parte do EPC, o GTIN ou o nome da zona.", button("Limpar a busca", clear))];
      }
      return [
        table([
          { label: "EPC" }, { label: "Item" }, { label: "Zona" }, { label: "Presente há", numeric: true },
          { label: "Sinal", numeric: true }, { label: "Leituras", numeric: true }, { label: "Confiança", numeric: true },
        ], visible.map(({ presence, identity }) => h("tr", {},
          h("td", {}, epcLink(presence.epc)),
          h("td", { class: "nowrap" }, describeItem(identity)),
          h("td", { class: "nowrap" }, presence.zone),
          h("td", { class: "num" }, since(presence.enteredAt, now)),
          h("td", { class: "num" }, h("span", { class: "with-signal" }, signal(presence.rssiDbm), decibels(presence.rssiDbm))),
          h("td", { class: "num" }, count(presence.readCount)),
          h("td", { class: "num" }, percent(presence.confidence)))), "Tags presentes"),
        matches.length > visible.length && h("div", { class: "center" },
          button(`Mostrar mais (${count(matches.length - visible.length)} restantes)`, () => {
            limit += PAGE;
            draw();
          }, { "data-key": "more" })),
      ];
    });
  };

  const refresh = async () => {
    tags = await api.tags();
    draw();
  };
  return { every: LIVE_INTERVAL, refresh };
}

function matchesQuery({ presence, identity }: TagView): boolean {
  const text = normalizeText(query.trim());
  const code = text.replaceAll(" ", "");
  return text === ""
    || presence.epc.toLowerCase().includes(code)
    || normalizeText(presence.zone).includes(text)
    || (identity.gtin ?? "").includes(code);
}
