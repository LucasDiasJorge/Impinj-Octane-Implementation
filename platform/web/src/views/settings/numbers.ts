import { button, h, panel, type Child } from "../../dom.js";
import { field, numberInput } from "../../fields.js";
import { capitalize, decimal } from "../../format.js";
import type { InsightSettings, PresenceSettings } from "../../settings-types.js";
import { missingNumbers, type SectionContext, type SectionForm } from "./section.js";

/** Um campo numérico de uma seção, com a explicação e o valor de fábrica. */
interface NumberField<K> {
  key: K;
  label: string;
  hint: string;
  unit?: string;
  /** Guardado de 0 a 1, mostrado de 0 a 100. */
  share?: boolean;
}

interface Group<K> {
  title: string;
  hint: string;
  fields: NumberField<K>[];
}

type Draft<T> = { [K in keyof T]: number | undefined };

/** Presença e insights são listas de limiares: a mesma tela serve às duas. */
function numbersForm<S extends "presence" | "insights", T extends PresenceSettings | InsightSettings>(
  section: S, subject: string, groups: Group<keyof T & string>[], read: (view: SectionContext<unknown>["view"]) => T, defaults: (view: SectionContext<unknown>["view"]) => T,
): SectionForm<S, Draft<T>> {
  const prefix = capitalize(section);
  const path = (key: string) => `${prefix}:${key}`;
  const all = groups.flatMap(group => group.fields);

  return {
    section,
    subject,
    toDraft: view => ({ ...read(view) }) as Draft<T>,
    toInput: draft => draft as never,
    check: draft => missingNumbers(all.map(item => [path(item.key), draft[item.key]])),
    body: ({ draft, view, touch, error }) => groups.map(group => panel(group.title, group.hint, [],
      h("div", { class: "field-grid wide-fields" }, ...group.fields.map(item => {
        const scale = item.share ? 100 : 1;
        const value = draft[item.key];
        const factory = defaults(view)[item.key] as number;
        const problem = error(path(item.key));
        return field({
          label: item.label, path: path(item.key),
          hint: `${item.hint} Padrão: ${decimal(factory * scale)}${item.share ? "%" : item.unit ? ` ${item.unit}` : ""}.`,
          error: problem && item.share ? "Use um valor de 1 a 100%." : problem,
        }, numberInput(value === undefined ? undefined : Math.round(value * scale * 1000) / 1000, typed => {
          draft[item.key] = (typed === undefined ? undefined : typed / scale) as Draft<T>[typeof item.key];
          touch();
        }, item.share ? "%" : item.unit));
      })))),
    actions: context => [restore(context, () => Object.assign(context.draft as object, defaults(context.view)))],
  };
}

function restore<D>(context: SectionContext<D>, apply: () => void): Child {
  return button("Preencher com os padrões", () => {
    apply();
    context.redraw();
  }, { class: "btn btn-ghost", "data-key": "defaults" });
}

export const presenceForm = numbersForm<"presence", PresenceSettings>("presence", "A detecção de presença", [
  {
    title: "Entrada", hint: "Quando uma tag deixa de ser relance e passa a contar como presente.",
    fields: [
      { key: "minReads", label: "Leituras para confirmar", hint: "Mais leituras descartam mais relances, mas atrasam a entrada.", unit: "leituras" },
      { key: "confirmWindowSeconds", label: "Dentro de quanto tempo", hint: "As leituras acima precisam caber nesta janela.", unit: "s" },
      { key: "instantConfirmRssiDbm", label: "Sinal que confirma na hora", hint: "Forte assim, a tag está perto e não espera repetição.", unit: "dBm" },
    ],
  },
  {
    title: "Saída", hint: "O tempo sem leitura até dar a saída é aprendido de cada tag. Estes são os limites.",
    fields: [
      { key: "minTimeoutSeconds", label: "Saída mais rápida", hint: "Nenhuma tag sai antes disso.", unit: "s" },
      { key: "defaultTimeoutSeconds", label: "Enquanto não aprende", hint: "Vale para uma tag recém-chegada.", unit: "s" },
      { key: "maxTimeoutSeconds", label: "Saída mais lenta", hint: "Teto para tags que respondem pouco.", unit: "s" },
      { key: "flapWindowSeconds", label: "Volta que revela saída falsa", hint: "Se a tag voltar antes disso, a plataforma passa a esperar mais por ela.", unit: "s" },
    ],
  },
  {
    title: "Troca de zona", hint: "Evita que uma tag entre duas antenas fique trocando de zona sem parar.",
    fields: [
      { key: "zoneHysteresisDb", label: "Vantagem de sinal para trocar", hint: "A nova zona precisa ler melhor por esta diferença.", unit: "dB" },
      { key: "zoneConfirmReads", label: "Leituras para confirmar a troca", hint: "Seguidas, na nova zona.", unit: "leituras" },
      { key: "zoneStaleSeconds", label: "Zona atual em silêncio", hint: "Sem leitura por este tempo, ela deixa de disputar a tag.", unit: "s" },
      { key: "transitWindowSeconds", label: "Lembrar da zona anterior", hint: "Uma tag que reaparece em outra zona dentro deste tempo completa o fluxo.", unit: "s" },
    ],
  },
  {
    title: "Limite de memória", hint: "Protege o leitor embarcado, que tem pouca memória.",
    fields: [
      { key: "maxTrackedTags", label: "Tags acompanhadas ao mesmo tempo", hint: "Acima disso, as vistas há mais tempo são esquecidas.", unit: "tags" },
    ],
  },
], view => view.presence, view => view.defaults.presence);

export const insightsForm = numbersForm<"insights", InsightSettings>("insights", "A sensibilidade dos insights", [
  {
    title: "Tags", hint: "O que faz uma tag, ou um grupo delas, chamar atenção.",
    fields: [
      { key: "parasiteAfterMinutes", label: "Tag parada na passagem", hint: "Mais que isso numa zona de passagem vira aviso.", unit: "min" },
      { key: "unstableFlaps", label: "Tag instável", hint: "Reentradas falsas na última hora para avisar.", unit: "vezes" },
      { key: "ghostRatio", label: "Leituras fantasma", hint: "Parte das tags de uma antena que nunca se confirma.", share: true },
      { key: "minTagsForGhostRatio", label: "Mínimo para julgar fantasmas", hint: "Com menos tags que isso, a antena não é avaliada.", unit: "tags" },
      { key: "dominantCompanyShare", label: "Empresa dominante", hint: "Acima desta parte, as tags de outras empresas são tratadas como de fora.", share: true },
      { key: "minTagsForCompanyProfile", label: "Mínimo para conhecer a empresa", hint: "Tags vistas antes de apontar as de fora.", unit: "tags" },
      { key: "minUnprogrammedTags", label: "Tags não gravadas", hint: "Quantas precisam aparecer para avisar.", unit: "tags" },
    ],
  },
  {
    title: "Equipamento e entrega", hint: "Quando desconfiar de uma antena, de um leitor ou da API externa.",
    fields: [
      { key: "weakSignalDropDb", label: "Queda de sinal da antena", hint: "Em relação ao normal dela.", unit: "dB" },
      { key: "readerOfflineMinutes", label: "Leitor fora do ar", hint: "Tempo desconectado até avisar.", unit: "min" },
      { key: "clockSkewSeconds", label: "Relógio do leitor", hint: "Diferença para o relógio da plataforma.", unit: "s" },
      { key: "deliveryStalledMinutes", label: "Entrega parada", hint: "Tempo sem conseguir entregar até avisar.", unit: "min" },
    ],
  },
  {
    title: "Volume", hint: "Compara cada hora com a mesma hora dos outros dias.",
    fields: [
      { key: "volumeAnomalyScore", label: "Quanto precisa fugir do normal", hint: "Em desvios da mediana. Menor avisa mais.", unit: "desvios" },
    ],
  },
  {
    title: "Ritmo", hint: "De quanto em quanto tempo a plataforma avalia e esquece.",
    fields: [
      { key: "evaluateEverySeconds", label: "Avaliar a cada", hint: "Menor reage antes e usa mais processador.", unit: "s" },
      { key: "resolveAfterSeconds", label: "Dar por resolvido após", hint: "Tempo sem o problema.", unit: "s" },
      { key: "dismissHours", label: "Silenciar por", hint: "Prazo do botão Silenciar.", unit: "h" },
      { key: "bucketSeconds", label: "Intervalo do gráfico do Painel", hint: "Só muda depois de reiniciar a plataforma.", unit: "s" },
    ],
  },
], view => view.insights, view => view.defaults.insights);
