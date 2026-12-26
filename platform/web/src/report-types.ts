// Espelha Reports/ReportModels.cs do host.
import type { InsightSeverity, InsightStatus, RuleAction, RuleMode } from "./types.js";

export interface Period {
  from: string;
  to: string;
  bucket: "hour" | "day";
  /** De quando em diante o histórico está completo; não vem quando ainda não há eventos. */
  historyStart?: string;
}

interface WithPeriod {
  period: Period;
}

export interface MovementTotals {
  entries: number;
  moves: number;
  exits: number;
  distinctTags: number;
}

export interface MovementReport extends WithPeriod {
  totals: MovementTotals;
  previous: MovementTotals;
  points: { at: string; entries: number; moves: number; exits: number }[];
  zones: { zone: string; arrivals: number; exits: number; distinctTags: number }[];
}

export interface CountPoint {
  at: string;
  count: number;
}

export interface FlowReport extends WithPeriod {
  flows: { flow: string; total: number; previous: number; distinctTags: number; points: CountPoint[] }[];
}

export interface ZoneDwell {
  zone: string;
  count: number;
  medianSeconds: number;
  p90Seconds: number;
  maxSeconds: number;
  histogram: number[];
}

export interface DwellReport extends WithPeriod {
  bounds: number[];
  zones: ZoneDwell[];
  longest: { epc: string; gtin?: string; zone: string; seconds: number; endedAt: string }[];
}

export interface ProductReport extends WithPeriod {
  totalProducts: number;
  products: {
    gtin?: string; companyPrefix?: string; scheme: string;
    entries: number; distinctTags: number; present: number; lastSeen: string;
  }[];
  companies: { companyPrefix?: string; entries: number; distinctTags: number }[];
}

export interface PeakReport extends WithPeriod {
  entries: number;
  occurrences: number[];
  cells: { weekday: number; hour: number; entries: number; average: number }[];
}

export interface ReaderReport extends WithPeriod {
  readers: {
    readerId: string; availability?: number; knownSeconds: number; downSeconds: number;
    outages: number; longestOutageSeconds: number;
  }[];
  outages: { readerId: string; start: string; end?: string; seconds: number; reason?: string }[];
  antennas: {
    readerId: string; antenna: number; zone: string; reads: number; ignored: number;
    sightings: number; ghosts: number; meanRssiDbm?: number; trend: number[];
  }[];
}

export interface FilterReport extends WithPeriod {
  reads: number;
  ignored: number;
  previousIgnoredShare: number;
  points: { at: string; accepted: number; ignored: number }[];
  rules: { ruleId: string; name?: string; action?: RuleAction; mode?: RuleMode; enabled: boolean; reads: number }[];
}

export interface DeliveryReport extends WithPeriod {
  delivered: number;
  requests: number;
  failures: number;
  rejected: number;
  meanDelaySeconds?: number;
  points: { at: string; delivered: number; requests: number; failures: number; rejected: number; meanDelaySeconds?: number }[];
}

export interface InsightReport extends WithPeriod {
  total: number;
  previousTotal: number;
  kinds: { kind: string; severity: InsightSeverity; count: number; lastAt: string }[];
  points: CountPoint[];
  occurrences: { at: string; kind: string; severity: InsightSeverity; title: string; message: string; status?: InsightStatus }[];
}

export interface Reports {
  movement: MovementReport;
  flows: FlowReport;
  dwell: DwellReport;
  products: ProductReport;
  peaks: PeakReport;
  readers: ReaderReport;
  filter: FilterReport;
  delivery: DeliveryReport;
  insights: InsightReport;
}

export type ReportName = keyof Reports;
