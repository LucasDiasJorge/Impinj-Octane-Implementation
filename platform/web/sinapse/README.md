# Sinapse UI

Cópia do kit de interface do [Sinapse](https://github.com/LucasDiasJorge/Sinapse) (`.claude/skills/sinapse-ui`, licença MIT em `LICENSE.txt`). O painel usa dele o roteador, os diálogos, a paleta de comandos, os avisos e as peças de base. As fontes têm licença própria, em `fonts/OFL.txt` e `fonts/NOTICE.txt`.

O visual do painel é próprio e vem por cima do kit: cores e formas em `../public/theme.css`, casca e telas em `../public/app.css`. Mude lá, não aqui.

## O que difere do original

- A OpenDyslexic saiu, e a Geist entrou no lugar como fonte padrão. Isso mexe em `sinapse.css`, `sinapse.js`, `sinapse.d.ts`, `theme-boot.js` e `fonts/`.
- O módulo de aulas (`lesson.js`) ficou de fora, porque o painel não o usa.

O script `scaffold.ts` do Sinapse copia o kit inteiro de novo e traria a OpenDyslexic de volta. Para atualizar, compare os arquivos e traga só o que interessa.
