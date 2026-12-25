import type {
  Analytics, EdgeRelease, EdgeView, EventPage, IgnoreRule, Insight, Overview, RuleInput, RulePreview, RuleView, TagDetail, TagView,
} from "./types.js";
import type { ReportName, Reports } from "./report-types.js";
import type { DeliveryInput, SectionInputs, SectionName, SettingsView, TestResult } from "./settings-types.js";

const KEY_STORAGE = "rfid-platform.api-key";

export class ApiError extends Error {
  /** @param fields Mensagens por campo, com a chave em minúsculas. */
  constructor(readonly status: number, message: string, readonly fields: ReadonlyMap<string, string> = new Map()) {
    super(message);
  }
}

export function hasApiKey(): boolean {
  return sessionStorage.getItem(KEY_STORAGE) !== null;
}

export function saveApiKey(key: string): void {
  sessionStorage.setItem(KEY_STORAGE, key);
}

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const headers: Record<string, string> = {};
  const key = sessionStorage.getItem(KEY_STORAGE);

  if (key) {
    headers["X-Api-Key"] = key;
  }
  if (body !== undefined) {
    headers["Content-Type"] = body instanceof Blob ? "application/zip" : "application/json";
  }

  const response = await fetch(`/api/v1${path}`, {
    method,
    headers,
    body: body === undefined || body instanceof Blob ? body : JSON.stringify(body),
  });

  if (!response.ok) {
    throw await readError(response);
  }

  const text = await response.text();
  return (text === "" ? undefined : JSON.parse(text)) as T;
}

/** Extrai as mensagens do ProblemDetails do ASP.NET. */
async function readError(response: Response): Promise<ApiError> {
  try {
    const problem = (await response.json()) as { detail?: string; title?: string; errors?: Record<string, string[]> };
    const fields = new Map(Object.entries(problem.errors ?? {}).map(([field, messages]) => [field.toLowerCase(), messages.join(" ")]));
    const message = fields.size > 0 ? [...fields.values()].join(" ") : (problem.detail ?? problem.title ?? fallback(response));
    return new ApiError(response.status, message, fields);
  } catch {
    return new ApiError(response.status, fallback(response));
  }
}

function fallback(response: Response): string {
  return `A plataforma não conseguiu atender ao pedido (código ${response.status}). Tente de novo.`;
}

export interface ReportQuery {
  from: string;
  to: string;
}

function reportPath(name: string, query: ReportQuery): string {
  const parameters = new URLSearchParams({
    from: query.from,
    to: query.to,
    utcOffsetMinutes: String(-new Date(query.to).getTimezoneOffset()),
  });
  return `/reports/${name}?${parameters}`;
}

export const api = {
  overview: () => request<Overview>("GET", "/overview"),
  analytics: (hours: number) => request<Analytics>("GET", `/analytics?hours=${hours}`),
  tags: () => request<TagView[]>("GET", "/tags"),
  tag: (epc: string) => request<TagDetail>("GET", `/tags/${encodeURIComponent(epc)}`),
  events: (type: string, epc: string, limit = 100) => {
    const parameters = new URLSearchParams({ latest: "true", limit: String(limit), ...(type && { type }), ...(epc && { epc }) });
    return request<EventPage>("GET", `/events?${parameters}`);
  },
  insights: () => request<Insight[]>("GET", "/insights"),
  applyInsight: (id: string) => request<IgnoreRule>("POST", `/insights/${id}/apply`),
  dismissInsight: (id: string) => request<Insight>("POST", `/insights/${id}/dismiss`),
  rules: () => request<RuleView[]>("GET", "/rules"),
  createRule: (rule: RuleInput) => request<IgnoreRule>("POST", "/rules", rule),
  updateRule: (id: string, rule: RuleInput) => request<IgnoreRule>("PUT", `/rules/${id}`, rule),
  deleteRule: (id: string) => request<void>("DELETE", `/rules/${id}`),
  previewRule: (rule: RuleInput) => request<RulePreview>("POST", "/rules/preview", rule),
  retryRejected: () => request<{ count: number }>("POST", "/delivery/rejected/retry"),
  report: <N extends ReportName>(name: N, query: ReportQuery) => request<Reports[N]>("GET", reportPath(name, query)),
  settings: () => request<SettingsView>("GET", "/settings"),
  saveSection: <S extends SectionName>(section: S, input: SectionInputs[S]) => request<SettingsView>("PUT", `/settings/${section}`, input),
  resetSection: (section: SectionName) => request<SettingsView>("DELETE", `/settings/${section}`),
  issueKey: (readerId: string) => request<{ key: string }>("POST", `/readers/${encodeURIComponent(readerId)}/key`),
  retryConfig: (readerId: string) => request<void>("POST", `/readers/${encodeURIComponent(readerId)}/retry-config`),
  cancelUpdate: (readerId: string) => request<void>("DELETE", `/readers/${encodeURIComponent(readerId)}/update`),
  releases: () => request<EdgeRelease[]>("GET", "/edge-releases"),
  uploadRelease: (file: File) => request<EdgeRelease>("POST", "/edge-releases", file),
  deleteRelease: (release: EdgeRelease) => request<void>("DELETE", `/edge-releases/${encodeURIComponent(release.version)}/${encodeURIComponent(release.runtime)}`),
  installRelease: (version: string, readers: string[]) =>
    request<EdgeView[]>("POST", `/edge-releases/${encodeURIComponent(version)}/install`, { readers }),
  testReader: (hostname: string) => request<TestResult>("POST", "/settings/readers/test", { hostname }),
  testDelivery: (input: DeliveryInput) => request<TestResult>("POST", "/settings/delivery/test", input),
};
