import { confirmDialog, toast } from "../../../sinapse/sinapse.js";
import { api } from "../../api.js";
import { button, empty, h, panel, run } from "../../dom.js";
import { check, field, numberInput, options as choices, select, textInput } from "../../fields.js";
import type { EdgeTuning, ReaderOptions } from "../../settings-types.js";
import { missingNumbers, type SectionContext, type SectionForm } from "./section.js";

const PORTS = [1, 2, 3, 4];
const MAX_PORT = 64;

interface ReaderDraft {
  id: string;
  options: Omit<ReaderOptions, "txPowerDbm" | "edge"> & {
    txPowerDbm: number | undefined;
    edge: { [name in keyof EdgeTuning]: number | undefined };
  };
  /** Portas que aparecem para marcar; crescem com "Mais antenas". */
  ports: number;
}

type Draft = ReaderDraft[];

function toDraft(id: string, options: ReaderOptions): ReaderDraft {
  const antennas = options.antennas.length === 0 ? [1] : options.antennas;
  const highest = Math.max(PORTS.length, ...antennas);
  return { id, options: { ...structuredClone(options), antennas }, ports: Math.min(MAX_PORT, Math.ceil(highest / 4) * 4) };
}

export const readersForm: SectionForm<"readers", Draft> = {
  section: "readers",
  subject: "O cadastro de leitores",
  toDraft: view => Object.entries(view.readers).map(([id, options]) => toDraft(id, options)),
  toInput: draft => Object.fromEntries(draft.map(({ id, options }) => [id.trim(), options as ReaderOptions])),
  check: draft => {
    const errors = missingNumbers([
      ...draft.filter(reader => reader.options.type === "octane")
        .map((reader): [string, number | undefined] => [`Readers:${reader.id.trim()}:TxPowerDbm`, reader.options.txPowerDbm]),
      ...draft.filter(reader => reader.options.connection === "edge").flatMap(reader => Object.entries(reader.options.edge)
        .map(([name, value]): [string, number | undefined] => [`Readers:${reader.id.trim()}:Edge:${name}`, value])),
    ]);
    const seen = new Set<string>();
    for (const { id, options } of draft) {
      const key = id.trim().toLowerCase();
      if (key === "") {
        errors.set("readers:", "Dê um nome ao leitor.");
      } else if (seen.has(key)) {
        errors.set(`readers:${key}`, "Já existe um leitor com este nome.");
      }
      if (options.antennas.length === 0) {
        errors.set(`readers:${key}:antennas`, "Ligue pelo menos uma antena.");
      }
      seen.add(key);
    }
    return errors;
  },
  body: context => [
    ...context.draft.length === 0
      ? [h("section", { class: "panel" }, empty("settings", "Nenhum leitor cadastrado", "Cadastre o primeiro com o endereço dele na rede. Sem um leitor por perto, use o simulador.", null, true))]
      : context.draft.map(reader => readerPanel(reader, context)),
    h("div", { class: "row row-wrap block" },
      button("Adicionar leitor", () => add(context, "octane"), { "data-key": "add-reader" }),
      button("Adicionar simulador", () => add(context, "simulator"), { class: "btn btn-ghost", "data-key": "add-simulator" })),
  ],
};

function add(context: SectionContext<Draft>, type: ReaderOptions["type"]): void {
  const base = type === "octane" ? "leitor" : "simulador";
  let number = 1;
  while (context.draft.some(reader => reader.id === `${base}-${number}`)) {
    number++;
  }
  const options: ReaderOptions = { ...structuredClone(context.view.defaults.reader), type, antennas: [1] };
  if (type === "simulator") {
    options.simulator = { ...options.simulator, transitsPerMinute: 6, staticTags: 3 };
  }
  context.draft.push(toDraft(`${base}-${number}`, options));
  context.redraw();
}

function readerPanel(reader: ReaderDraft, context: SectionContext<Draft>): HTMLElement {
  const { options } = reader;
  const { touch, redraw, error } = context;
  const path = (name = "") => `Readers:${reader.id.trim()}${name && `:${name}`}`;
  const key = context.draft.indexOf(reader);
  const remote = options.connection === "edge";

  const removeReader = async () => {
    const confirmed = await confirmDialog("As tags presentes nele saem com o motivo “leitor removido”. O histórico continua. Só vale depois de Salvar.",
      { title: `Remover ${reader.id}?`, okLabel: "Remover", danger: true });
    if (confirmed) {
      context.draft.splice(context.draft.indexOf(reader), 1);
      redraw();
    }
  };

  return panel(reader.id || "Leitor sem nome", options.type === "simulator" ? "Simulador, sem hardware" : "Leitor Impinj", [
    h("span", { "data-reader-state": reader.id }),
    button("Remover", () => void run(removeReader), { class: "btn btn-ghost btn-danger btn-sm", "data-key": `remove-${key}` }),
  ],
    h("div", { class: "field-grid" },
      field({
        label: "Nome", path: path(), error: error(path()),
        hint: remote ? "Aparece nos eventos e nas zonas. Se mudar, refaça as zonas e gere outra chave." : "Aparece nos eventos e nas zonas. Se mudar, refaça as zonas dele.",
      },
        textInput(reader.id, value => { reader.id = value; touch(); }, { maxlength: 64 })),
      options.type === "octane" && field({
        label: "Endereço", path: path("Hostname"), error: error(path("Hostname")), optional: remote,
        hint: remote ? "Vazio quando o edge roda dentro do leitor. Se ele roda ao lado, o IP do leitor visto de lá." : "IP ou nome na rede, como speedwayr-10-25-32.local.",
      }, remote ? textInput(options.hostname, value => { options.hostname = value.trim(); touch(); }) : hostname(reader, touch))),
    choices("Quem lê", options.connection, [
      { value: "direct", label: "Direto", hint: "A plataforma se conecta ao leitor pela rede." },
      { value: "edge", label: "Remoto (edge)", hint: "Um programa no leitor lê, filtra, guarda se a rede cair e envia para cá." },
    ], value => { options.connection = value; redraw(); }),
    remote && h("div", { class: "edge-slot", "data-edge": reader.id }),
    antennas(reader, context, path("Antennas"), key),
    options.type === "octane" ? hardware(reader, context, path, key) : simulator(reader, context, path),
    remote && edgeTuning(reader, context, path, key));
}

/** Só confere a porta do leitor; não abre sessão nem derruba quem estiver conectado. */
function hostname({ options }: ReaderDraft, touch: () => void): HTMLElement {
  const input = textInput(options.hostname, value => { options.hostname = value.trim(); touch(); }, { placeholder: "192.168.0.50" });
  const test = button("Testar", () => void run(async () => {
    test.disabled = true;
    try {
      const result = await api.testReader(options.hostname);
      toast(result.message, { type: result.ok ? "ok" : "error", timeout: result.ok ? 4_500 : 0 });
    } finally {
      test.disabled = false;
    }
  }));
  return h("div", { class: "row" }, input, test);
}

function antennas(reader: ReaderDraft, { touch, redraw, error }: SectionContext<Draft>, path: string, key: number): HTMLElement {
  const { options } = reader;
  const problem = error(path);
  const ports = Array.from({ length: reader.ports }, (_, index) => index + 1);

  return h("fieldset", { class: "checks" }, h("legend", {}, "Antenas ligadas"),
    ...ports.map(port => check(String(port), options.antennas.includes(port), checked => {
      options.antennas = checked
        ? [...options.antennas, port].sort((left, right) => left - right)
        : options.antennas.filter(antenna => antenna !== port);
      if (!checked) {
        delete options.antennaPowerDbm[port];
      }
      touch();
      redraw();
    }, { "data-key": `antenna-${key}-${port}`, "aria-invalid": problem ? "true" : undefined })),
    reader.ports < MAX_PORT && button("Mais antenas", () => {
      reader.ports = Math.min(MAX_PORT, reader.ports * 2);
      redraw();
    }, { class: "btn btn-ghost btn-sm", "data-key": `ports-${key}` }),
    problem && h("p", { class: "field-error" }, problem));
}

function hardware(reader: ReaderDraft, context: SectionContext<Draft>, path: (name: string) => string, key: number): HTMLElement {
  const { options } = reader;
  const { touch, error, view } = context;
  const perAntenna = options.antennas.map(antenna => field({
    label: `Antena ${antenna}`, optional: true, path: path(`AntennaPowerDbm:${antenna}`), error: error(path(`AntennaPowerDbm:${antenna}`)),
  }, numberInput(options.antennaPowerDbm[antenna], value => {
    if (value === undefined) {
      delete options.antennaPowerDbm[antenna];
    } else {
      options.antennaPowerDbm[antenna] = value;
    }
    touch();
  }, "dBm", { placeholder: options.txPowerDbm })));

  const advanced = Object.keys(options.antennaPowerDbm).length > 0 || options.rxSensitivityDbm !== undefined
    || ["RxSensitivityDbm", "SearchMode", "Session"].some(name => error(path(name)) !== undefined);

  return h("div", {},
    h("div", { class: "field-grid" },
      field({
        label: "Potência", path: path("TxPowerDbm"), error: error(path("TxPowerDbm")),
        hint: "Mais potência lê mais longe, e mais do que não devia. Um Speedway vai de 10 a 32,5 dBm, ou 31,5 com PoE.",
      }, numberInput(options.txPowerDbm, value => { options.txPowerDbm = value; touch(); }, "dBm", { step: 0.25 }))),
    h("details", { class: "more", open: advanced }, h("summary", { "data-key": `advanced-${key}` }, "Ajustes avançados"),
      perAntenna.length > 0 && h("fieldset", {}, h("legend", {}, "Potência por antena, quando for diferente"), h("div", { class: "field-grid" }, ...perAntenna)),
      h("div", { class: "field-grid" },
        field({
          label: "Sensibilidade", optional: true, path: path("RxSensitivityDbm"), error: error(path("RxSensitivityDbm")),
          hint: "Descarta sinais mais fracos que isto. Vazio usa a máxima do leitor.",
        }, numberInput(options.rxSensitivityDbm, value => { options.rxSensitivityDbm = value; touch(); }, "dBm")),
        field({
          label: "Modo de busca", path: path("SearchMode"), error: error(path("SearchMode")),
          hint: "DualTarget mantém a tag respondendo, que é do que a presença precisa.",
        }, select(options.searchMode, view.choices.searchModes.map(mode => ({ value: mode, label: mode })), value => { options.searchMode = value; touch(); })),
        field({
          label: "Sessão", path: path("Session"), error: error(path("Session")), hint: "Só mude com leitores próximos um do outro.",
        }, select(String(options.session), ["0", "1", "2", "3"].map(value => ({ value, label: value })), value => { options.session = Number(value); touch(); }))),
      check("Ler o TID junto com o EPC. É o que permite achar EPC repetido em chips diferentes.", options.fastId, checked => { options.fastId = checked; touch(); })));
}

function simulator({ options }: ReaderDraft, { touch, error }: SectionContext<Draft>, path: (name: string) => string): HTMLElement {
  const { simulator: simulated } = options;
  const number = (name: "transitsPerMinute" | "staticTags" | "ghostsPerMinute", label: string, hint: string) => {
    const full = path(`Simulator:${name}`);
    return field({ label, hint, path: full, error: error(full) }, numberInput(simulated[name], value => { simulated[name] = value ?? 0; touch(); }, undefined, { min: 0 }));
  };
  return h("div", { class: "field-grid" },
    number("transitsPerMinute", "Passagens por minuto", "Tags que atravessam as antenas em ordem."),
    number("staticTags", "Tags paradas", "Ficam no campo o tempo todo."),
    number("ghostsPerMinute", "Relances por minuto", "Tags distantes, lidas uma vez só."));
}

function edgeTuning({ options }: ReaderDraft, { touch, error }: SectionContext<Draft>, path: (name: string) => string, key: number): HTMLElement {
  const number = (name: keyof EdgeTuning, label: string, unit: string, hint: string) => {
    const full = path(`Edge:${name}`);
    return field({ label, hint, path: full, error: error(full) }, numberInput(options.edge[name], value => { options.edge[name] = value; touch(); }, unit, { min: 0 }));
  };
  const failed = Object.keys(options.edge).some(name => error(path(`Edge:${name}`)) !== undefined);

  return h("details", { class: "more", open: failed }, h("summary", { "data-key": `edge-${key}` }, "Ajustes do edge"),
    h("div", { class: "field-grid" },
      number("windowSeconds", "Juntar leituras por", "s", "Leituras repetidas da mesma tag viram um registro só. Mais tempo gasta menos rede."),
      number("ignoredWindowSeconds", "Juntar ignoradas por", "s", "As ignoradas pelo filtro vão resumidas, só para os relatórios."),
      number("bufferMegabytes", "Guardar até", "MB", "Espaço no edge para quando a rede cair. Se encher, as mais antigas se perdem.")));
}
