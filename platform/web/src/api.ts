import type {
  Analytics, EventPage, IgnoreRule, Insight, Overview, RuleInput, RulePreview, RuleView, TagDetail, TagView,
} from "./types.js";

const KEY_STORAGE = "rfid-platform.api-key";

export class ApiError extends Error {
  constructor(readonly status: number, message: string) {
    super(message);
  }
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
    headers["Content-Type"] = "application/json";
  }

  const response = await fetch(`/api/v1${path}`, {
    method,
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
  });

  if (!response.ok) {
    throw new ApiError(response.status, await describeError(response));
  }

  return (response.status === 204 ? undefined : await response.json()) as T;
}

/** Extrai a mensagem do ProblemDetails do ASP.NET. */
async function describeError(response: Response): Promise<string> {
  try {
    const problem = (await response.json()) as { detail?: string; title?: string; errors?: Record<string, string[]> };
    const messages = Object.values(problem.errors ?? {}).flat();
    return messages.length > 0 ? messages.join(" ") : (problem.detail ?? problem.title ?? `Erro ${response.status}`);
  } catch {
    return `Erro ${response.status}`;
  }
}

export const api = {
  overview: () => request<Overview>("GET", "/overview"),
  analytics: (hours: number) => request<Analytics>("GET", `/analytics?hours=${hours}`),
  tags: () => request<TagView[]>("GET", "/tags"),
  tag: (epc: string) => request<TagDetail>("GET", `/tags/${encodeURIComponent(epc)}`),
  events: (type: string) =>
    request<EventPage>("GET", `/events?latest=true&limit=100${type ? `&type=${encodeURIComponent(type)}` : ""}`),
  insights: () => request<Insight[]>("GET", "/insights"),
  applyInsight: (id: string) => request<IgnoreRule>("POST", `/insights/${id}/apply`),
  dismissInsight: (id: string) => request<Insight>("POST", `/insights/${id}/dismiss`),
  rules: () => request<RuleView[]>("GET", "/rules"),
  createRule: (rule: RuleInput) => request<IgnoreRule>("POST", "/rules", rule),
  updateRule: (id: string, rule: RuleInput) => request<IgnoreRule>("PUT", `/rules/${id}`, rule),
  deleteRule: (id: string) => request<void>("DELETE", `/rules/${id}`),
  previewRule: (rule: RuleInput) => request<RulePreview>("POST", "/rules/preview", rule),
  retryRejected: () => request<{ count: number }>("POST", "/delivery/rejected/retry"),
};
