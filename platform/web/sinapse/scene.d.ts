export declare const STAGE: {
    w: number;
    h: number;
};
declare const SCENE_ICONS: {
    user: "<circle cx=\"12\" cy=\"8\" r=\"3.4\"/><path d=\"M5 20c.8-3.6 3.6-5.5 7-5.5s6.2 1.9 7 5.5\"/>";
    phone: string;
    server: string;
    db: string;
    cache: "<path d=\"M13 3 5 13.5h6L10 21l8-10.5h-6z\"/>";
    queue: string;
    lb: string;
    worker: string;
    service: string;
    cdn: "<circle cx=\"12\" cy=\"12\" r=\"8.5\"/><path d=\"M3.5 12h17M12 3.5c2.4 2.3 3.6 5.1 3.6 8.5s-1.2 6.2-3.6 8.5c-2.4-2.3-3.6-5.1-3.6-8.5s1.2-6.2 3.6-8.5z\"/>";
    table: string;
    index: "<circle cx=\"12\" cy=\"5\" r=\"2\"/><circle cx=\"5.5\" cy=\"18\" r=\"2\"/><circle cx=\"18.5\" cy=\"18\" r=\"2\"/><path d=\"M12 7v4.5m0 0-5.5 4.5m5.5-4.5 5.5 4.5\"/>";
    box: string;
    mail: string;
    disk: string;
};
export type Tone = 'accent' | 'ok' | 'warn' | 'danger' | 'violet' | 'ink';
export type NodeKind = keyof typeof SCENE_ICONS;
export interface Point {
    x: number;
    y: number;
}
/** Um nó: x e y são o centro, no palco de 760 × 400. */
export interface SceneNode extends Point {
    kind: NodeKind;
    label?: string;
    sub?: string;
    tone?: Tone;
    badge?: string; /** 0 a 1: a barra de carga no pé */
    load?: number;
    down?: boolean;
    dim?: boolean;
    hot?: boolean;
    w?: number;
    h?: number;
}
export interface SceneLink {
    from: string;
    to: string;
    label?: string;
    style?: 'dashed' | 'fail' | 'faint';
    bend?: number;
}
export interface SceneFlow {
    link: string;
    back?: boolean;
    tone?: Tone; /** 1 a 12 pontinhos */
    n?: number; /** segundos */
    dur?: number;
}
/** Uma área atrás dos nós (camada, rede, contexto delimitado): centro e tamanho. */
export interface Zone extends Point {
    w: number;
    h: number;
    label?: string;
    tone?: Tone;
    style?: 'dashed' | 'faint';
    labelAt?: 'top' | 'bottom';
}
export interface Cell {
    t?: string | number;
    sub?: string;
    tone?: Tone;
    dim?: boolean;
    hot?: boolean;
    empty?: boolean;
}
export interface CellPointer {
    id?: string;
    at: number;
    label?: string;
    tone?: Tone;
    side?: 'above' | 'below';
}
/** Uma fileira de caixinhas (log, partições, faixas de chave): x e y são o centro da fileira. */
export interface CellRow extends Point {
    items: (Cell | string | number)[];
    cw?: number;
    ch?: number;
    gap?: number; /** numera as células a partir daqui */
    index?: number;
    label?: string;
    pointers?: CellPointer[];
}
/** Onde a figura fica (centro e tamanho); sem isto, ela usa o palco inteiro. */
export interface FigureBox extends Point {
    w: number;
    h: number;
}
export type TimelineItem = {
    type: 'bar';
    id?: string;
    lane: string;
    from: number;
    to: number;
    label?: string;
    tone?: Tone;
    style?: 'dashed' | 'fail' | 'faint';
} | {
    type: 'msg';
    id?: string;
    from: string;
    to: string;
    at: number;
    end?: number;
    label?: string;
    tone?: Tone;
    style?: 'dashed' | 'fail';
} | {
    type: 'dot';
    id?: string;
    lane: string;
    at: number;
    label?: string;
    below?: boolean;
    tone?: Tone;
} | {
    type: 'mark';
    id?: string;
    at: number;
    label?: string;
    tone?: Tone;
};
export interface Timeline {
    box?: FigureBox;
    span?: [number, number];
    axis?: string;
    ticks?: {
        at: number;
        label?: string;
    }[];
    lanes: {
        id: string;
        label?: string;
        sub?: string;
        tone?: Tone;
    }[];
    items: TimelineItem[];
}
interface ChartCommon {
    box?: FigureBox;
    title?: string;
    x?: string;
    y?: string;
    unit?: string;
    tickUnit?: string;
    min?: number;
    max?: number;
    refs?: {
        id?: string;
        value: number;
        label?: string;
        tone?: Tone;
        below?: boolean;
        at?: 'left' | 'right';
    }[];
    marks?: {
        id?: string;
        at: number;
        label?: string;
        tone?: Tone;
        row?: number;
    }[];
}
export interface BarChart extends ChartCommon {
    type?: 'bars';
    bars: {
        id?: string;
        label?: string;
        value: number;
        tone?: Tone;
        note?: string;
        dim?: boolean;
    }[];
    gap?: number;
    values?: boolean;
}
export interface LineChart extends ChartCommon {
    type: 'line';
    series: {
        id: string;
        label?: string;
        tone?: Tone;
        style?: 'dashed';
        dots?: boolean;
        points: [number, number][];
    }[];
    xticks?: number[];
    xunit?: string;
    xmin?: number;
    xmax?: number;
}
export type Chart = BarChart | LineChart;
export interface Scene {
    nodes?: Record<string, SceneNode>;
    links?: Record<string, SceneLink>;
    flows?: SceneFlow[];
    zones?: Record<string, Zone>;
    cells?: Record<string, CellRow>;
    timeline?: Timeline;
    chart?: Chart;
}
export interface SceneOptions {
    motion?: boolean;
    label?: string;
}
export interface Stage {
    update(scene: Scene, options?: {
        instant?: boolean;
    }): void;
    destroy(): void;
}
/** Cria o palco dentro de host. Entre um update e outro, o que tem o mesmo id desliza, o novo aparece e o que saiu some. */
export declare function createScene(host: HTMLElement, { motion, label }?: SceneOptions): Stage;
export {};
