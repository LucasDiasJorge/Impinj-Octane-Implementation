// Espelha Settings/SettingsModels.cs e as opções do host.
import type { RuleAction } from "./types.js";

export type SectionName = "general" | "readers" | "zones" | "presence" | "filter" | "insights" | "delivery";

export interface GeneralSettings {
  site: string;
  retentionDays: number;
}

export interface SimulatorOptions {
  seed: number;
  transitsPerMinute: number;
  staticTags: number;
  ghostsPerMinute: number;
  failingAntenna: number;
  failAfterSeconds: number;
}

/** Quanto o edge junta e guarda antes de enviar. */
export interface EdgeTuning {
  windowSeconds: number;
  ignoredWindowSeconds: number;
  bufferMegabytes: number;
}

export interface ReaderOptions {
  type: "octane" | "simulator";
  connection: "direct" | "edge";
  hostname: string;
  antennas: number[];
  txPowerDbm: number;
  antennaPowerDbm: Record<string, number>;
  rxSensitivityDbm?: number;
  searchMode: string;
  session: number;
  fastId: boolean;
  edge: EdgeTuning;
  simulator: SimulatorOptions;
}

export type ZoneKind = "transit" | "storage";

export interface ZoneSettings {
  zones: Record<string, { kind: ZoneKind; sources: string[] }>;
  flows: { name: string; from: string; to: string }[];
}

export interface PresenceSettings {
  minReads: number;
  confirmWindowSeconds: number;
  instantConfirmRssiDbm: number;
  minTimeoutSeconds: number;
  defaultTimeoutSeconds: number;
  maxTimeoutSeconds: number;
  flapWindowSeconds: number;
  transitWindowSeconds: number;
  zoneHysteresisDb: number;
  zoneConfirmReads: number;
  zoneStaleSeconds: number;
  maxTrackedTags: number;
}

export interface InsightSettings {
  evaluateEverySeconds: number;
  bucketSeconds: number;
  resolveAfterSeconds: number;
  dismissHours: number;
  parasiteAfterMinutes: number;
  dominantCompanyShare: number;
  minTagsForCompanyProfile: number;
  minUnprogrammedTags: number;
  ghostRatio: number;
  minTagsForGhostRatio: number;
  unstableFlaps: number;
  weakSignalDropDb: number;
  clockSkewSeconds: number;
  readerOfflineMinutes: number;
  deliveryStalledMinutes: number;
  volumeAnomalyScore: number;
}

export interface FilterSettings {
  defaultAction: RuleAction;
}

interface DeliveryBase {
  enabled: boolean;
  url?: string;
  format: "events" | "legacy";
  eventTypes: string[];
  batchSize: number;
  timeoutSeconds: number;
  maxBackoffSeconds: number;
  maxPending: number;
}

/** Sem o valor, o cabeçalho ou o segredo guardado continua como está. */
export interface DeliveryInput extends DeliveryBase {
  headers: { name: string; value?: string }[];
  signingSecret?: string;
}

export interface DeliveryView extends DeliveryBase {
  headerNames: string[];
  hasSigningSecret: boolean;
}

export interface SectionInputs {
  general: GeneralSettings;
  readers: Record<string, ReaderOptions>;
  zones: ZoneSettings;
  presence: PresenceSettings;
  filter: FilterSettings;
  insights: InsightSettings;
  delivery: DeliveryInput;
}

export interface SettingsView {
  origins: Record<SectionName, { fromPanel: boolean; updatedAt?: string }>;
  general: GeneralSettings;
  readers: Record<string, ReaderOptions>;
  zones: ZoneSettings;
  presence: PresenceSettings;
  filter: FilterSettings;
  insights: InsightSettings;
  delivery: DeliveryView;
  choices: { searchModes: string[]; eventTypes: string[] };
  system: {
    version: string;
    runtime: string;
    environment: string;
    databasePath: string;
    databaseBytes: number;
    hasApiKey: boolean;
    startedAt: string;
  };
  defaults: { presence: PresenceSettings; insights: InsightSettings; reader: ReaderOptions };
}

export interface TestResult {
  ok: boolean;
  message: string;
  milliseconds: number;
}
