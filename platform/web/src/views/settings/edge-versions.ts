import { confirmDialog, need, openDialog, toast } from "../../../sinapse/sinapse.js";
import { api } from "../../api.js";
import { append, badge, button, empty, h, mount, panel, run, table } from "../../dom.js";
import { check } from "../../fields.js";
import { ago, bytes, fullMoment, plural } from "../../format.js";
import type { EdgeRelease, EdgeUpdate, EdgeView } from "../../types.js";

export interface EdgeVersions {
  element: HTMLElement;
  show: (edges: EdgeView[], releases: EdgeRelease[], now: string) => void;
}

/** Versões do programa dos leitores remotos. Fica escondido enquanto não houver nenhum. */
export function edgeVersions(refresh: () => Promise<void>): EdgeVersions {
  const element = h("div", { class: "block" });

  return {
    element,
    show: (edges, releases, now) => mount(element, [edges.map(edge => [edge.readerId, edge.version, edge.package, edge.update]), releases, now.slice(0, 16)], () =>
      edges.length === 0 && releases.length === 0 ? []
        : [packages(edges, releases, refresh), edges.length > 0 && inReaders(edges, now, refresh)]),
  };
}

function packages(edges: EdgeView[], releases: EdgeRelease[], refresh: () => Promise<void>): HTMLElement {
  const versions = [...new Set(releases.map(release => release.version))];

  return panel("Versões do edge", "O programa dos leitores remotos. Enviar um pacote só o guarda aqui; nenhum leitor muda até você instalar.",
    [uploadButton(refresh)],
    releases.length === 0
      ? empty("settings", "Nenhuma versão guardada", "Gere o pacote com dotnet publish, como explica o README, e envie o zip aqui.", null, true)
      : table([{ label: "Versão" }, { label: "Aparelho" }, { label: "Tamanho", numeric: true }, { label: "Recebida" }, { label: "Ações", hidden: true }],
        versions.flatMap(version => releases.filter(release => release.version === version).map((release, index) => h("tr", {},
          h("td", {}, index === 0 ? h("b", {}, version) : h("span", { class: "sr-only" }, version)),
          h("td", { class: "mono" }, release.runtime),
          h("td", { class: "num" }, bytes(release.bytes)),
          h("td", { class: "nowrap" }, fullMoment(release.createdAt)),
          h("td", { class: "num nowrap" },
            index === 0 && edges.length > 0 && button("Instalar", () => void run(() => install(version, edges, refresh)), { class: "btn btn-sm", "data-key": `install-${version}` }),
            button("Apagar", () => void run(() => remove(release, refresh)), { class: "btn btn-ghost btn-sm", "data-key": `delete-${release.sha256}` }))))),
        "Versões guardadas na central"));
}

function inReaders(edges: EdgeView[], now: string, refresh: () => Promise<void>): HTMLElement {
  return panel("Versão em cada leitor",
    "A troca é feita em um leitor por vez, e o próximo só começa quando o anterior volta a ler. Se a versão não servir, o leitor retoma a de antes sozinho.", [],
    table([{ label: "Leitor" }, { label: "Em uso" }, { label: "Troca de versão" }, { label: "Ações", hidden: true }],
      edges.map(edge => h("tr", {},
        h("td", {}, h("b", {}, edge.readerId)),
        h("td", { class: "nowrap" }, edge.version ?? "–", edge.package && h("span", { class: "faint" }, ` ${edge.package.runtime}`)),
        h("td", {}, edge.update ? progress(edge.update, isHeld(edge.update, edges), now) : h("span", { class: "muted" }, "Nenhuma pedida")),
        h("td", { class: "num nowrap" }, ...edge.update ? decisions(edge.readerId, edge.update, isHeld(edge.update, edges), refresh) : []))),
      "Versão em cada leitor remoto"));
}

/** Parada por uma falha em outro leitor, e não só esperando a vez. */
function isHeld(update: EdgeUpdate, edges: EdgeView[]): boolean {
  return edges.some(edge => edge.readerId === update.waitingFor && edge.update?.state === "failed");
}

function progress(update: EdgeUpdate, held: boolean, now: string): HTMLElement {
  if (held) {
    return h("div", { class: "edge-note" }, badge("warn", `${update.version} suspensa`),
      h("span", { class: "small muted" }, `Ela não serviu em ${update.waitingFor}, e este leitor ficou como estava.`));
  }
  switch (update.state) {
    case "queued": return h("div", { class: "edge-note" }, badge("idle", `${update.version} na fila`),
      h("span", { class: "small muted" }, update.waitingFor ? `Esperando ${update.waitingFor} terminar.` : "Começa no próximo contato."));
    case "installing": return h("div", { class: "edge-note" }, badge("accent", `Baixando a ${update.version}`),
      h("span", { class: "small muted" }, `Começou ${ago(update.changedAt, now)}. O leitor continua lendo.`));
    case "testing": return h("div", { class: "edge-note" }, badge("accent", `${update.version} em teste`),
      h("span", { class: "small muted" }, "Fica se o leitor voltar a ler em até 5 minutos."));
    case "done": return badge("ok", `${update.version} instalada`);
    case "failed": return h("div", { class: "edge-note" }, badge("danger", `${update.version} não serviu`),
      h("span", { class: "small muted" }, `O leitor segue com a anterior: ${update.error ?? "sem motivo informado"}.`));
  }
}

function decisions(readerId: string, update: EdgeUpdate, held: boolean, refresh: () => Promise<void>): (HTMLElement | false)[] {
  if (update.state === "done") {
    return [];
  }
  return [
    (held || update.state === "failed") && button(held ? "Instalar assim mesmo" : "Tentar de novo", () => void run(async () => {
      await api.installRelease(update.version, [readerId]);
      await refresh();
    }), { class: "btn btn-sm", "data-key": `again-${readerId}` }),
    update.state !== "testing" && button(update.state === "failed" ? "Esquecer" : "Cancelar", () => void run(async () => {
      await api.cancelUpdate(readerId);
      await refresh();
    }), { class: "btn btn-ghost btn-sm", "data-key": `cancel-${readerId}` }),
  ];
}

function uploadButton(refresh: () => Promise<void>): HTMLElement {
  const input = h("input", {
    type: "file", accept: ".zip,application/zip", hidden: true,
    onchange: () => void run(async () => {
      const file = input.files?.[0];
      input.value = "";
      if (!file) {
        return;
      }
      upload.disabled = true;
      upload.textContent = "Enviando…";
      try {
        const release = await api.uploadRelease(file);
        toast(`Versão ${release.version} para ${release.runtime} guardada. Nenhum leitor mudou ainda.`, { type: "ok" });
        await refresh();
      } finally {
        upload.disabled = false;
        upload.textContent = "Enviar pacote";
      }
    }),
  });
  const upload = button("Enviar pacote", () => input.click(), { class: "btn btn-ghost", "data-key": "upload-release" });
  return h("div", {}, input, upload);
}

async function install(version: string, edges: EdgeView[], refresh: () => Promise<void>): Promise<void> {
  const chosen = new Set(edges.filter(edge => edge.version !== version).map(edge => edge.readerId));

  const confirmed = await openDialog({
    title: `Instalar a ${version}`,
    actions: [{ label: "Cancelar", value: false }, { label: "Instalar", value: true, primary: true }],
    onOpen: dialog => append(need(".dialog-body", dialog), [
      h("p", {}, "Cada leitor para de ler por alguns segundos na troca. As etiquetas presentes não ganham saída falsa."),
      h("fieldset", { class: "checks" }, h("legend", {}, "Leitores"),
        ...edges.map(edge => check(`${edge.readerId}${edge.version ? ` (${edge.version})` : ""}`, chosen.has(edge.readerId), checked => {
          if (checked) {
            chosen.add(edge.readerId);
          } else {
            chosen.delete(edge.readerId);
          }
        }))),
    ]),
  });

  if (!confirmed) {
    return;
  }
  if (chosen.size === 0) {
    toast("Escolha pelo menos um leitor.", { type: "error" });
    return;
  }
  await api.installRelease(version, [...chosen]);
  toast(`${plural(chosen.size, "leitor vai", "leitores vão")} receber a ${version}, um por vez.`, { type: "ok" });
  await refresh();
}

async function remove(release: EdgeRelease, refresh: () => Promise<void>): Promise<void> {
  const confirmed = await confirmDialog("Os leitores que já usam esta versão continuam com ela. Para instalar em outros, será preciso enviar o pacote de novo.",
    { title: `Apagar a ${release.version} para ${release.runtime}?`, okLabel: "Apagar", danger: true });
  if (confirmed) {
    await api.deleteRelease(release);
    await refresh();
  }
}
