import type { Point, Scene } from './scene.js';
type Layer = 'back' | 'mid' | 'top';
type Style = Record<string, string>;
export type FigureLayers = Record<Layer, SVGElement>;
/** O palco do desenho: o tamanho, a escala horizontal e a conversão do palco das aulas (760 × 400) para ele. */
export interface FigureView {
    w: number;
    h: number;
    sx: number;
    toView(x: number, y: number): Point;
}
interface Extra {
    attrs?: Record<string, string | number>; /** largura máxima do texto */
    fit?: number; /** de onde o elemento novo entra */
    enter?: Style;
}
export interface FigureItem extends Extra {
    key: string;
    layer: Layer;
    tag: 'rect' | 'text' | 'path' | 'circle';
    cls: string;
    style: Style;
    text?: string;
}
/** Um número como a tela mostra: vírgula decimal, uma casa no máximo, e a unidade (%, /s grudados; o resto com espaço). */
export declare function formatValue(value: number | null | undefined, unit?: string): string;
/** Os elementos de todas as figuras de uma cena, cada um com a camada em que vai (back, mid ou top). */
export declare function figureItems(scene: Scene, view: FigureView, prefix: string): FigureItem[];
/** Aperta um texto que passou da largura máxima (a fonte pode ser larga). */
export declare function fitText(node: SVGTextElement): void;
/**
 * Põe os elementos nas camadas ({ back, mid, top }): o que tem a mesma chave continua (e a transição de CSS leva da
 * posição velha à nova), o novo entra (com o estilo de entrada, se houver, e invisível, e no quadro seguinte vai ao
 * final), o que sumiu sai com fadeOut. Elementos que continuam não mudam de lugar no DOM, para não perder a transição.
 */
export declare function reconcileFigures(layers: FigureLayers, items: FigureItem[], { animate, fadeOut }: {
    animate: boolean;
    fadeOut(node: Element): void;
}): void;
export {};
