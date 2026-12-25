import { normalizeText } from "../sinapse/sinapse.js";
import { button, empty, h, iconButton, panel, replace, table, type Child } from "./dom.js";
import { count } from "./format.js";

const PAGE = 50;
const SEARCH_FROM = 16;

export type Value = string | number | undefined;

export interface SheetColumn<T> {
  label: string;
  /** Unidade do valor cru, para o cabeçalho do CSV. */
  unit?: string;
  numeric?: boolean;
  nowrap?: boolean;
  /** Valor cru, para o CSV e para a busca. */
  value: (row: T) => Value;
  /** Como mostrar na tela, quando não for o valor cru. */
  cell?: (row: T) => Child;
}

/** Coluna que só existe na tela, como uma tendência. */
export interface ScreenColumn<T> {
  label: string;
  cell: (row: T) => Child;
  value?: undefined;
  numeric?: boolean;
  nowrap?: boolean;
}

export interface Sheet<T> {
  /** Nome do arquivo CSV. */
  name: string;
  title: string;
  hint?: string;
  columns: (SheetColumn<T> | ScreenColumn<T>)[];
  rows: T[];
  empty: string;
  /** Com gráfico, a tabela fica a um clique. */
  chart?: () => Child;
}

interface State {
  asTable: boolean;
  query: string;
  limit: number;
}

const states = new Map<string, State>();

/** Painel de relatório: gráfico e/ou tabela da mesma informação, com busca e CSV. */
export function sheetPanel<T>(sheet: Sheet<T>, period: string): HTMLElement {
  const state = states.get(sheet.name) ?? { asTable: false, query: "", limit: PAGE };
  states.set(sheet.name, state);

  const holder = h("div", {});
  const draw = () => replace(holder, [build()]);

  const build = () => {
    if (sheet.rows.length === 0) {
      return panel(sheet.title, sheet.hint, [], empty("chart", "Nada neste período", sheet.empty, null, true));
    }
    const showChart = sheet.chart !== undefined && !state.asTable;
    return panel(sheet.title, sheet.hint, [
      sheet.chart && button(state.asTable ? "Ver gráfico" : "Ver tabela", () => {
        state.asTable = !state.asTable;
        draw();
      }, { class: "btn btn-ghost btn-sm", "data-key": `view-${sheet.name}` }),
      iconButton("download", `Baixar ${sheet.title} em CSV`, () => download(sheet, period), { "data-key": `csv-${sheet.name}` }),
    ], showChart ? sheet.chart?.() : body());
  };

  const body = () => {
    const list = h("div", {});
    drawRows(list);

    if (sheet.rows.length < SEARCH_FROM || sheet.chart) {
      return list;
    }
    const search = h("input", {
      type: "search", class: "sheet-search", placeholder: "Buscar nesta tabela", "aria-label": `Buscar em ${sheet.title}`, "data-key": `search-${sheet.name}`,
      oninput: () => {
        state.query = search.value;
        state.limit = PAGE;
        drawRows(list);
      },
    });
    search.value = state.query;
    return h("div", {}, search, list);
  };

  const drawRows = (list: HTMLElement) => {
    const query = normalizeText(state.query.trim());
    const matches = query === "" ? sheet.rows
      : sheet.rows.filter(row => normalizeText(sheet.columns.map(column => column.value?.(row) ?? "").join(" ")).includes(query));
    const visible = matches.slice(0, sheet.chart ? matches.length : state.limit);

    replace(list, matches.length === 0
      ? [empty("search", `Nada com “${state.query.trim()}”`, "Tente outra palavra, ou limpe a busca.", null, true)]
      : [
          h("div", { class: sheet.chart ? "table-limit" : undefined }, table(sheet.columns, visible.map(row => h("tr", {}, ...sheet.columns.map(column =>
            h("td", { class: [column.numeric && "num", column.nowrap && "nowrap"].filter(Boolean).join(" ") || undefined },
              show(column, row))))), sheet.title)),
          matches.length > visible.length && h("div", { class: "center" },
            button(`Mostrar mais (${count(matches.length - visible.length)} restantes)`, () => {
              state.limit += PAGE;
              drawRows(list);
            }, { class: "btn btn-sm", "data-key": `more-${sheet.name}` })),
        ]);
  };

  draw();
  return holder;
}

function show<T>(column: SheetColumn<T> | ScreenColumn<T>, row: T): Child {
  if (column.cell) {
    return column.cell(row);
  }
  const value = column.value?.(row);
  return typeof value === "number" ? count(value) : (value ?? "–");
}

/** Ponto e vírgula, vírgula decimal e BOM: abre certo no Excel em português. */
function download<T>(sheet: Sheet<T>, period: string): void {
  const columns = sheet.columns.filter((column): column is SheetColumn<T> => column.value !== undefined);
  const lines = [
    columns.map(column => quote(column.unit ? `${column.label} (${column.unit})` : column.label)),
    ...sheet.rows.map(row => columns.map(column => quote(column.value(row)))),
  ].map(cells => cells.join(";"));

  const link = h("a", {
    href: URL.createObjectURL(new Blob([`\uFEFF${lines.join("\r\n")}\r\n`], { type: "text/csv;charset=utf-8" })),
    download: `rfid-${sheet.name}-${period}.csv`,
  });
  link.click();
  window.setTimeout(() => URL.revokeObjectURL(link.href), 10_000);
}

function quote(value: Value): string {
  if (value === undefined) {
    return "";
  }
  if (typeof value === "number") {
    return String(Math.round(value * 1000) / 1000).replace(".", ",");
  }
  // Um nome vindo de fora que comece com = + - @ viraria fórmula ao abrir na planilha.
  const safe = /^[=+\-@\t\r]/.test(value) ? `'${value}` : value;
  return /[;"\r\n]/.test(safe) ? `"${safe.replaceAll('"', '""')}"` : safe;
}
