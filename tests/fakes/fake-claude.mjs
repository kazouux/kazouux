#!/usr/bin/env node
// Faux exécutable « claude » pour les tests : aucune connexion réseau, aucun quota consommé.
// Son comportement est lu dans $CLAUDE_CONFIG_DIR/fake.json (l'environnement de l'agent est nettoyé
// par le Workshop : seule CLAUDE_CONFIG_DIR est transmise). Chaque appel est journalisé dans
// $CLAUDE_CONFIG_DIR/calls.jsonl avec les noms des variables sensibles reçues (jamais leurs valeurs).
import fs from "node:fs";
import path from "node:path";

const configDir = process.env.CLAUDE_CONFIG_DIR || "";
const behaviour = (() => {
  try { return JSON.parse(fs.readFileSync(path.join(configDir, "fake.json"), "utf8")); } catch { return {}; }
})();
const args = process.argv.slice(2);
const sensitive = Object.keys(process.env).filter((k) => /^(ANTHROPIC_|CLAUDE_CODE_OAUTH|CLAUDE_CODE_USE_)/.test(k));
const record = (extra) => {
  if (!configDir) return;
  fs.appendFileSync(path.join(configDir, "calls.jsonl"), JSON.stringify({ args, sensitive, configDir, ...extra }) + "\n");
};

if (args[0] === "auth" && args[1] === "status") {
  record({ kind: "status" });
  const status = {
    loggedIn: behaviour.loggedIn ?? true,
    authMethod: behaviour.authMethod ?? "claude.ai",
    apiProvider: behaviour.apiProvider ?? "firstParty",
    configDirectory: behaviour.reportedConfigDir ?? configDir,
  };
  if (behaviour.email) status.email = behaviour.email;
  process.stdout.write(JSON.stringify(status, null, 2) + "\n");
  process.exit(0);
}

if (args.includes("-p")) {
  const prompt = fs.readFileSync(0, "utf8");
  const pick = (key) => (prompt.match(new RegExp(`"${key}":\\s*"([^"]+)"`)) || [])[1];
  const runId = pick("runId"), missionId = pick("missionId"), baseCommit = pick("baseCommit");
  const sessionIdx = args.indexOf("--session-id");
  const resumeIdx = args.indexOf("--resume");
  const sessionId = sessionIdx >= 0 ? args[sessionIdx + 1] : resumeIdx >= 0 ? args[resumeIdx + 1] : "none";
  record({ kind: "print", missionId, sessionId, resumed: resumeIdx >= 0 });

  const calls = fs.readFileSync(path.join(configDir, "calls.jsonl"), "utf8").split("\n").filter((l) => l.includes('"print"')).length;
  const mode = (behaviour.modes || [])[calls - 1] || behaviour.mode || "ok";

  if (mode === "quota") {
    process.stdout.write(JSON.stringify({ type: "result", subtype: "success", is_error: true, result: "Claude AI usage limit reached|" + (behaviour.resetUnix || 1893456000), session_id: sessionId }));
    process.exit(1);
  }
  if (mode === "billing") {
    process.stderr.write("Credit balance is too low\n");
    process.exit(1);
  }
  if (mode === "auth") {
    process.stderr.write("Invalid API key · Please run /login\n");
    process.exit(1);
  }
  if (mode === "hang") {
    setInterval(() => {}, 1000);
  } else {
    fs.mkdirSync("Assets/Scripts", { recursive: true });
    fs.writeFileSync(`Assets/Scripts/Fake_${missionId}.cs`, `// écrit par le faux claude pour ${missionId}\n`);
    const result = { format: "unity-workshop/result@1", runId, missionId, baseCommit, status: "done", summary: `Faux agent : ${missionId} traité.`, filesChanged: [`Assets/Scripts/Fake_${missionId}.cs`], checks: [] };
    process.stdout.write(JSON.stringify({ type: "result", subtype: "success", is_error: false, result: "Terminé.\n```json\n" + JSON.stringify(result, null, 2) + "\n```", session_id: sessionId, total_cost_usd: 0 }));
    process.exit(0);
  }
} else {
  process.stderr.write("fake-claude : commande non prise en charge\n");
  process.exit(2);
}
