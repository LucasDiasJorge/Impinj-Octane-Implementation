// Espelha os contratos JSON do host C# (Api/Contracts.cs e modelos do Core).

export type InsightSeverity = "info" | "warning" | "critical";
export type InsightStatus = "active" | "resolved" | "dismissed" | "applied";
export type RuleAction = "ignore" | "allow";
export type RuleMode = "enforce" | "monitor";
export type ReaderState = "connecting" | "online" | "offline";

export interface TagIdentity {
  epc: string;
  scheme: string;
  uri?: string;
  companyPrefix?: string;
  gtin?: string;
  sscc?: string;
  serial?: string;
}

export interface PresentTag {
  epc: string;
  tid?: string;
  zone: string;
  readerId: string;
  antenna: number;
  enteredAt: string;
  zoneSince: string;
  lastSeen: string;
  readCount: number;
  rssiDbm?: number;
  timeoutSeconds: number;
  confidence: number;
}

export interface TagView {
  presence: PresentTag;
  identity: TagIdentity;
  chip?: string;
}

export interface TagDetail {
  identity: TagIdentity;
  tid?: string;
  chip?: string;
  presence?: PresentTag;
  history: PlatformEvent[];
}

export interface PlatformEvent {
  sequence: number;
  id: string;
  type: string;
  occurredAt: string;
  tag?: TagIdentity;
  readerId?: string;
  antenna?: number;
  zone?: string;
  previousZone?: string;
  flow?: string;
  rssiDbm?: number;
  readCount?: number;
  dwellSeconds?: number;
  confidence?: number;
  reason?: string;
  insight?: { id: string; kind: string; severity: InsightSeverity; title: string; message: string };
}

export interface EventPage {
  events: PlatformEvent[];
  nextCursor: number;
  hasMore: boolean;
}

export interface RuleMatch {
  epcs?: string[];
  epcPrefix?: string;
  epcRegex?: string;
  tidPrefix?: string;
  companyPrefixes?: string[];
  schemes?: string[];
  readerIds?: string[];
  antennas?: number[];
  rssiBelowDbm?: number;
}

export interface RuleInput {
  name: string;
  action: RuleAction;
  mode: RuleMode;
  enabled: boolean;
  expiresAt?: string;
  note?: string;
  match: RuleMatch;
}

export interface IgnoreRule extends RuleInput {
  id: string;
  origin: string;
  createdAt: string;
}

export interface RuleView {
  rule: IgnoreRule;
  hits: { reads: number; lastHitAt?: string; lastEpc?: string };
}

export interface RulePreview {
  readsAnalyzed: number;
  readsMatched: number;
  tagsAnalyzed: number;
  tagsMatched: number;
  presentTagsAffected: number;
  sampleEpcs: string[];
  warning?: string;
}

export interface Insight {
  id: string;
  status: InsightStatus;
  raisedAt: string;
  updatedAt: string;
  recurrences: number;
  finding: {
    kind: string;
    severity: InsightSeverity;
    title: string;
    message: string;
    recommendation: string;
    suggestedRule?: IgnoreRule;
  };
}

export interface TrafficPoint {
  at: string;
  accepted: number;
  ignored: number;
  total: number;
}

export interface ReaderStatus {
  id: string;
  source: string;
  state: ReaderState;
  since: string;
  lastReadAt?: string;
  lastError?: string;
  /** Quanto o relógio da central está à frente do relógio do leitor. */
  clockSkewSeconds?: number;
}

export type EdgeState = "noKey" | "waiting" | "connected" | "lost";

/** O edge que cuida de um leitor remoto. */
export interface EdgeView {
  readerId: string;
  state: EdgeState;
  keyHint?: string;
  keyCreatedAt?: string;
  lastContactAt?: string;
  coveredUntil?: string;
  version?: string;
  runtime?: string;
  startedAt?: string;
  configApplied: boolean;
  /** Em uso, mas o leitor ainda não voltou a ler com ela. */
  configTesting: boolean;
  /** O leitor não voltou a ler com ela, e o edge ficou com a anterior. */
  configRejected: boolean;
  configError?: string;
  health?: { restarts: number; restartReason?: string; safeMode: boolean; storageError?: string };
  package?: { runtime: string; sha256?: string };
  update?: EdgeUpdate;
  storedBytes: number;
  storedSince?: string;
  rawReads: number;
  records: number;
  lostReads: number;
}

export type EdgeUpdateState = "queued" | "installing" | "testing" | "done" | "failed";

/** Versão pedida para um edge e em que ponto ela está. */
export interface EdgeUpdate {
  version: string;
  state: EdgeUpdateState;
  error?: string;
  changedAt: string;
  /** De qual leitor depende para começar. */
  waitingFor?: string;
}

/** Pacote do edge guardado na central, para um tipo de aparelho. */
export interface EdgeRelease {
  version: string;
  runtime: string;
  sha256: string;
  bytes: number;
  createdAt: string;
}

export interface AntennaHealth {
  readerId: string;
  antenna: number;
  zone: string;
  reads: number;
  ignoredShare: number;
  meanRssiDbm?: number;
  ghostRatio?: number;
  lastReadAt: string;
  trend: number[];
}

export interface DeliveryStatus {
  enabled: boolean;
  pending: number;
  rejected: number;
  delivered: number;
  consecutiveFailures: number;
  oldestPendingAt?: string;
  lastSuccessAt?: string;
  nextAttemptAt?: string;
  lastError?: string;
  dropped: number;
}

export interface Overview {
  site: string;
  now: string;
  totals: {
    startedAt: string;
    reads: number;
    ignoredReads: number;
    tagEvents: number;
    ghostTags: number;
    presentTags: number;
    noiseReduction: number;
  };
  droppedReads: number;
  eventsLast24Hours: Record<string, number>;
  traffic: { bucketSeconds: number; points: TrafficPoint[] };
  readers: ReaderStatus[];
  edges: EdgeView[];
  antennas: AntennaHealth[];
  delivery: DeliveryStatus;
}

export interface Analytics {
  hours: number;
  entries: number;
  peakHour?: { hour: string; entries: number };
  zones: { zone: string; arrivals: number; medianDwellSeconds?: number; p90DwellSeconds?: number }[];
  flows: { flow: string; count: number }[];
}
