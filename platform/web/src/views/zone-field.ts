import { h } from "../dom.js";
import { count, duration, plural, since } from "../format.js";
import type { Analytics, AntennaHealth, TagView } from "../types.js";
import { showTag } from "./tag-dialog.js";
import { openZone } from "./tags.js";

/** Acima disto os pontos deixam de ser contáveis; o número grande e o "+N" dizem o resto. */
const MAX_MARKS = 140;
const LEAVE_MS = 260;
const READING_SECONDS = 15;
const MINUTE = 60_000;

/** Tempo na zona, do mais novo ao mais antigo. */
const AGES = [
  { until: 5 * MINUTE, label: "até 5 min" },
  { until: 60 * MINUTE, label: "até 1 h" },
  { until: Infinity, label: "mais tempo" },
];

export interface ZoneData {
  tags: TagView[];
  antennas: AntennaHealth[];
  analytics: Analytics;
  now: string;
}

export interface ZoneField {
  element: HTMLElement;
  update: (data: ZoneData) => void;
}

/** Uma ficha por zona e uma marca por tag presente. As marcas entram e saem no lugar, sem redesenhar as outras. */
export function zoneField(): ZoneField {
  const cards = new Map<string, ZoneCard>();
  const grid = h("div", { class: "zones" });
  const flows = h("p", { class: "zone-flows" });
  const section = h("section", { hidden: true },
    h("div", { class: "section-head" }, h("h2", {}, "Agora no local"), h("div", { class: "legend" },
      h("span", {}, "Cada marca é uma tag, pelo tempo na zona:"),
      ...AGES.map(({ label }, age) => h("span", {}, h("i", { class: "mark", "data-age": age }), label)))),
    grid, flows);

  const update = ({ tags, antennas, analytics, now }: ZoneData) => {
    const byZone = Map.groupBy(tags, tag => tag.presence.zone);
    // Na ordem das antenas, que costuma ser a do caminho físico.
    const names = new Set([...antennas.map(antenna => antenna.zone), ...byZone.keys()]);

    for (const [name, card] of cards) {
      if (!names.has(name)) {
        card.element.remove();
        cards.delete(name);
      }
    }
    for (const name of names) {
      let card = cards.get(name);
      if (!card) {
        card = zoneCard(name);
        cards.set(name, card);
        grid.append(card.element);
      }
      const lastRead = Math.max(0, ...antennas.filter(antenna => antenna.zone === name).map(antenna => Date.parse(antenna.lastReadAt)));
      card.update(byZone.get(name) ?? [], analytics.zones.find(zone => zone.zone === name), lastRead, now);
    }

    section.hidden = names.size === 0;
    flows.hidden = analytics.flows.length === 0;
    flows.replaceChildren("Fluxos nas últimas 24 horas: ", ...analytics.flows.map(flow =>
      h("a", { class: "chip", href: "#/relatorios/fluxos" }, flow.flow, h("b", {}, count(flow.count)))));
  };

  return { element: section, update };
}

interface ZoneCard {
  element: HTMLElement;
  update: (tags: TagView[], activity: Analytics["zones"][number] | undefined, lastRead: number, now: string) => void;
}

function zoneCard(name: string): ZoneCard {
  const total = h("span", { class: "zone-total" });
  const unit = h("span", { class: "muted" });
  const reading = h("span", { class: "zone-reading" });
  const more = h("span", { class: "zone-more" });
  const arrivals = h("dd", {});
  const dwell = h("dd", {});
  const tip = h("div", { class: "chart-tip", hidden: true, role: "status" });
  const field = h("div", { class: "marks", tabindex: 0, role: "group" });
  const marks = new Map<string, HTMLElement>();
  let tags = new Map<string, TagView>();
  let selected = "";
  let drawn = false;

  const select = (epc: string) => {
    marks.get(selected)?.classList.remove("is-on");
    const mark = marks.get(epc);
    const tag = tags.get(epc);
    selected = mark && tag ? epc : "";
    tip.hidden = !selected;
    if (!mark || !tag) {
      return;
    }
    mark.classList.add("is-on");
    tip.replaceChildren(
      h("div", { class: "mono" }, `…${epc.slice(-8)}`),
      h("div", { class: "chart-tip-title" }, `aqui há ${since(tag.presence.zoneSince, new Date().toISOString())}`));
    const box = element.getBoundingClientRect();
    const target = mark.getBoundingClientRect();
    const half = tip.offsetWidth / 2;
    tip.style.left = `${Math.min(Math.max(target.left - box.left + target.width / 2, half + 8), box.width - half - 8)}px`;
    tip.style.top = `${target.top - box.top - tip.offsetHeight - 8}px`;
  };
  const epcOf = (event: Event) => event.target instanceof HTMLElement ? event.target.dataset["epc"] ?? "" : "";

  field.addEventListener("pointermove", event => select(epcOf(event)));
  field.addEventListener("pointerleave", () => select(""));
  field.addEventListener("blur", () => select(""));
  field.addEventListener("click", event => epcOf(event) && showTag(epcOf(event)));
  field.addEventListener("keydown", event => {
    const step = event.key === "ArrowRight" ? 1 : event.key === "ArrowLeft" ? -1 : 0;
    if (step !== 0) {
      event.preventDefault();
      const order = [...marks.keys()];
      const next = order.indexOf(selected) + step;
      select(order[Math.min(order.length - 1, Math.max(0, next))] ?? "");
    } else if (event.key === "Enter" && selected) {
      showTag(selected);
    }
  });

  const element = h("article", { class: "zone" },
    h("header", {}, h("h3", {}, h("a", { href: "#/tags", onclick: () => openZone(name) }, name)), reading),
    h("div", { class: "zone-count" }, total, unit),
    field, tip,
    h("dl", { class: "zone-facts" },
      h("div", {}, h("dt", {}, "Chegadas em 24 h"), arrivals),
      h("div", {}, h("dt", {}, "Permanência"), dwell)));

  const drawMarks = (now: number) => {
    const visible = [...tags.values()].slice(0, MAX_MARKS);
    const present = new Set(visible.map(tag => tag.presence.epc));

    for (const [epc, mark] of marks) {
      if (!present.has(epc)) {
        marks.delete(epc);
        mark.classList.add("is-leaving");
        window.setTimeout(() => mark.remove(), LEAVE_MS);
      }
    }
    for (const { presence } of visible) {
      let mark = marks.get(presence.epc);
      if (!mark) {
        // Na primeira carga elas já estavam lá: só anima quem chegar depois.
        mark = h("i", { class: drawn ? "mark is-arriving" : "mark", "data-epc": presence.epc });
        marks.set(presence.epc, mark);
        field.append(mark);
      }
      const stayed = now - Date.parse(presence.zoneSince);
      mark.dataset["age"] = String(AGES.findIndex(age => stayed < age.until));
    }
    const hidden = tags.size - visible.length;
    more.textContent = hidden > 0 ? `+${count(hidden)}` : "";
    field.append(more);
    drawn = true;
  };

  return {
    element,
    update: (present, activity, lastRead, now) => {
      const ordered = present.toSorted((left, right) => left.presence.zoneSince.localeCompare(right.presence.zoneSince));
      tags = new Map(ordered.map(tag => [tag.presence.epc, tag]));
      total.textContent = count(tags.size);
      unit.textContent = tags.size === 1 ? "tag agora" : "tags agora";

      const idle = (Date.parse(now) - lastRead) / 1000;
      reading.classList.toggle("is-live", idle < READING_SECONDS);
      reading.textContent = lastRead === 0 ? "" : idle < READING_SECONDS ? "lendo" : `parada há ${duration(idle)}`;
      arrivals.textContent = count(activity?.arrivals ?? 0);
      dwell.textContent = duration(activity?.medianDwellSeconds);

      field.setAttribute("aria-label", `${plural(tags.size, "tag", "tags")} em ${name}. Use as setas para percorrer e Enter para abrir.`);
      drawMarks(Date.parse(now));
      if (selected) {
        select(selected);
      }
    },
  };
}
