// Compila o TypeScript e copia os estáticos para o wwwroot do host.
import { spawnSync } from "node:child_process";
import { cpSync, mkdirSync, rmSync } from "node:fs";
import { createRequire } from "node:module";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = dirname(fileURLToPath(import.meta.url));
const output = join(root, "..", "src", "Rfid.Platform.Host", "wwwroot");
const compiler = createRequire(import.meta.url).resolve("typescript/bin/tsc");

rmSync(output, { recursive: true, force: true });
mkdirSync(output, { recursive: true });
cpSync(join(root, "public"), output, { recursive: true });

const args = [compiler, "--project", root, ...process.argv.slice(2)];
const { status } = spawnSync(process.execPath, args, { stdio: "inherit" });
process.exit(status ?? 1);
