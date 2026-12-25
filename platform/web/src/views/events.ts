import { need } from "../../sinapse/sinapse.js";
import { api, ApiError } from "../api.js";
import { button, empty, h, loading, mount, pageHead, searchBox, table } from "../dom.js";
import { eventNames, eventType, fullDay, plural, time } from "../format.js";
import { LIVE_INTERVAL, type Live } from "../screen.js";
import type { EventPage, PlatformEvent } from "../types.js";
import { detail, epcLink, eventIcon, place } from "./tag-dialog.js";

const SEARCH_DELAY = 300;

let type = "";
let epc = "";

export function eventsScreen(view: HTMLElement): Live {
  let timer = 0;
  let request = 0;

  const lead = h("span", {}, "Carregando…");
  const list = h("div", {}, loading());
  const reload = () => void refresh().catch(() => undefined);

  const search = searchBox("Buscar por EPC completo", "Buscar eventos de um EPC", epc, value => {
    epc = value;
    window.clearTimeout(timer);
    timer = window.setTimeout(reload, SEARCH_DELAY);
  });
  const types = h("select", {
    "aria-label": "Tipo de evento",
    onchange: () => {
      type = types.value;
      reload();
    },
  }, h("option", { value: "" }, "Todos os tipos"), ...Object.entries(eventNames).map(([value, label]) => h("option", { value }, label)));
  types.value = type;

  const clear = () => {
    type = "";
    epc = "";
    need<HTMLInputElement>("input", search).value = "";
    types.value = "";
    reload();
  };

  view.append(h("div", { class: "page" },
    pageHead("Eventos", lead),
    h("div", { class: "toolbar" }, h("div", { class: "toolbar-row" }, search, types)),
    list));

  const refresh = async () => {
    const current = ++request;
    let page: EventPage;
    try {
      page = await api.events(type, epc.replaceAll(/\s/g, ""));
    } catch (error) {
      if (!(error instanceof ApiError) || error.status !== 400) {
        throw error;
      }
      page = { events: [], nextCursor: 0, hasMore: false };
    }
    if (current !== request) {
      return;
    }

    lead.textContent = page.hasMore ? "Os 100 mais recentes" : plural(page.events.length, "evento", "eventos");
    mount(list, [page.events.map(event => event.id), type, epc], () => {
      if (page.events.length > 0) {
        return [table([{ label: "Hora" }, { label: "Evento" }, { label: "O quê" }, { label: "Onde" }, { label: "Detalhe" }],
          eventRows(page.events), "Eventos recentes")];
      }
      return [type || epc
        ? empty("search", "Nenhum evento com esse filtro", "Confira o EPC inteiro, ou volte a ver todos os tipos.", button("Limpar filtros", clear))
        : empty("list", "Nenhum evento ainda", "Entradas, mudanças de zona e saídas aparecem aqui.")];
    });
  };
  return { every: LIVE_INTERVAL, refresh };
}

/** Uma linha de título a cada dia, para a coluna de hora não repetir a data. */
function eventRows(events: PlatformEvent[]): HTMLTableRowElement[] {
  let current = "";
  return events.flatMap(event => {
    const day = fullDay(event.occurredAt);
    const changed = day !== current;
    current = day;
    return changed ? [h("tr", { class: "day-row" }, h("th", { colspan: 5, scope: "rowgroup" }, day)), eventRow(event)] : [eventRow(event)];
  });
}

function eventRow(event: PlatformEvent): HTMLTableRowElement {
  return h("tr", {},
    h("td", { class: "nowrap num-text" }, time(event.occurredAt)),
    h("td", { class: "nowrap" }, h("span", { class: "with-tile" }, eventIcon(event.type), eventType(event.type))),
    h("td", {}, event.tag ? epcLink(event.tag.epc) : (event.insight?.title ?? event.readerId ?? "–")),
    h("td", { class: "nowrap" }, place(event)),
    h("td", {}, detail(event)));
}
