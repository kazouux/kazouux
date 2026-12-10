"use strict";

// ------------------------------------------------------------------ libellés

const MISSION = {
  pending: ["En attente", ""],
  running: ["En cours", "info"],
  done: ["Terminée", "ok"],
  blocked: ["Bloquée", "bad"],
  waitingQuota: ["En attente de quota", "warn"],
  waitingManual: ["Relais manuel", "warn"],
  interrupted: ["Interrompue", "warn"],
  failed: ["Échouée", "bad"],
  cancelled: ["Annulée", ""],
};
const RUN = {
  ready: ["Prête à lancer", "info"],
  running: ["En cours", "info"],
  paused: ["En pause", "warn"],
  waitingQuota: ["En attente de quota", "warn"],
  blocked: ["Bloquée", "bad"],
  completed: ["Terminée", "ok"],
  archived: ["Archivée", ""],
};
const CHECK = {
  passed: ["Réussi", "ok"],
  failed: ["Échec", "bad"],
  notRun: ["Non exécuté", ""],
  unavailable: ["Indisponible", "warn"],
  todo: ["À faire par vous", "info"],
  blocked: ["Bloqué", "bad"],
};
const CATEGORY = {
  files: "Modification de fichiers",
  compilation: "Compilation C#",
  editorScripts: "Scripts Editor",
  tests: "Tests exécutés",
  agentReview: "Relecture QA",
  manualPlay: "Essai en jeu",
};
const AUTH = {
  notApplicable: ["Relais manuel", "info"],
  notConfigured: ["Non configuré", ""],
  verified: ["Automatisation autorisée", "ok"],
  unverified: ["Non vérifié — relais manuel", "warn"],
  refused: ["Refusé", "bad"],
};
const MODES = { manual: "Relais manuel", claudeCode: "Claude Code (automatique)", simulated: "Simulé (test sans quota)" };
const SCENARIOS = ["normal", "quota", "quota-sans-heure", "interruption", "echec", "facturation-inconnue", "resultat-autre-mission"];

// ------------------------------------------------------------------ utilitaires

const $ = (id) => document.getElementById(id);
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const badge = ([label, cls]) => `<span class="badge ${cls}">${esc(label)}</span>`;
const fmtTime = (s) => (s ? new Date(s).toLocaleTimeString("fr-FR", { hour: "2-digit", minute: "2-digit", second: "2-digit" }) : "");

let state = null;
let lastDiffKey = "";
// Brouillons et erreurs du relais manuel, conservés entre deux rafraîchissements.
const relayDrafts = {};
const relayErrors = {};
let busy = false;

function toast(message, isError = false) {
  const t = $("toast");
  t.textContent = message;
  t.className = "toast show" + (isError ? " error" : "");
  clearTimeout(toast.timer);
  toast.timer = setTimeout(() => (t.className = "toast"), isError ? 9000 : 4000);
}

async function api(method, path, body) {
  const opts = { method, headers: { "X-Workshop": "1" } };
  if (body !== undefined) {
    opts.headers["Content-Type"] = "application/json";
    opts.body = JSON.stringify(body);
  }
  const res = await fetch("/api" + path, opts);
  const type = res.headers.get("content-type") || "";
  const data = type.includes("json") ? await res.json() : await res.text();
  if (!res.ok && res.status !== 422) throw new Error((data && data.error) || `Erreur ${res.status}`);
  return { status: res.status, data };
}

async function copyText(text) {
  try {
    await navigator.clipboard.writeText(text);
  } catch {
    const ta = document.createElement("textarea");
    ta.value = text;
    document.body.appendChild(ta);
    ta.select();
    document.execCommand("copy");
    ta.remove();
  }
}

// ------------------------------------------------------------------ rendu

function renderProject(s) {
  const p = s.project;
  $("demoBtn").disabled = !s.demoAvailable;
  if (!p) {
    $("projectInfo").innerHTML = `<p class="muted">Aucun projet sélectionné. Choisissez un dossier ou utilisez le projet de démonstration.</p>`;
    $("initGitBtn").classList.add("hidden");
    return;
  }
  const ed = p.editor;
  const edBadge = ed.path ? badge(["Détecté", "ok"]) : badge([ed.match === "compatible" ? "Version proche disponible" : "Introuvable", "warn"]);
  const git = p.git;
  const gitText = !git.isRepo ? badge(["Pas de dépôt Git", "bad"])
    : !git.head ? badge(["Aucun commit", "warn"])
    : `${esc(git.branch)} · <span class="path">${esc(git.headShort)}</span> ${git.isDirty ? badge([`${git.changeCount} modification(s) locale(s)`, "warn"]) : badge(["Propre", "ok"])}`;
  $("projectInfo").innerHTML = `<dl class="kv">
    <dt>Projet</dt><dd><strong>${esc(p.name)}</strong></dd>
    <dt>Dossier</dt><dd class="path">${esc(p.path)}</dd>
    <dt>Version</dt><dd>${esc(p.unity.version || "inconnue")}${p.unity.error ? ` <span class="muted small">(${esc(p.unity.error)})</span>` : ""}</dd>
    <dt>Éditeur</dt><dd>${edBadge} <span class="small">${esc(ed.message)}</span>${ed.path ? `<div class="path">${esc(ed.path)}</div>` : ""}</dd>
    <dt>Git</dt><dd>${gitText}</dd>
    ${p.openInEditor ? `<dt>Unity</dt><dd>${badge(["Projet ouvert dans Unity", "info"])}</dd>` : ""}
  </dl>`;
  $("initGitBtn").classList.toggle("hidden", git.isRepo);
  if (document.activeElement !== $("unityPath")) $("unityPath").value = s.unityEditorPath || "";
}

function renderConnections(s) {
  const items = [
    `<li><strong>Lead — ChatGPT</strong>${badge(["Relais manuel", "info"])}
      <span class="detail">Copier/coller dans votre conversation ChatGPT (abonnement inclus). Aucune connexion automatique n'est activée.</span></li>`,
  ];
  for (const a of s.agents) {
    const st = a.mode === "manual" ? AUTH.notApplicable : AUTH[a.lastCheck?.state] || ["À vérifier", ""];
    items.push(`<li><strong>${esc(a.roleName)} — ${esc(a.label)}</strong>${badge(st)}
      <span class="detail">${esc(MODES[a.mode])}${a.lastCheck ? " · " + esc(a.lastCheck.summary) : a.mode !== "manual" ? " · cliquez sur « Vérifier » dans l'association des sessions." : ""}</span></li>`);
  }
  $("connections").innerHTML = items.join("");

  const forms = $("agentForms");
  if (forms.contains(document.activeElement)) return; // ne pas écraser une saisie en cours
  forms.innerHTML = s.agents.map((a) => `
    <div class="agent-form" data-role="${a.role}">
      <h3>${esc(a.roleName)} — ${esc(a.label)}</h3>
      <label>Mode</label>
      <select data-field="mode">${Object.entries(MODES).map(([k, v]) => `<option value="${k}" ${a.mode === k ? "selected" : ""}>${v}</option>`).join("")}</select>
      <div data-show="claudeCode">
        <label>Dossier de configuration Claude Code (CLAUDE_CONFIG_DIR)</label>
        <input type="text" data-field="configDir" value="${esc(a.configDir || "")}" placeholder="%LOCALAPPDATA%\\UnityWorkshop\\claude-profiles\\${a.role}" spellcheck="false">
        <label>Compte attendu (facultatif, stocké uniquement sur ce PC)</label>
        <input type="text" data-field="expectedAccount" value="${esc(a.expectedAccount || "")}" placeholder="adresse du compte Claude ${esc(a.label.slice(-1))}" spellcheck="false">
        <label class="check" style="margin-top:8px"><input type="checkbox" data-field="extraUsageDisabledConfirmed" ${a.extraUsageDisabledConfirmed ? "checked" : ""}>
          J'ai vérifié que l'usage supplémentaire payant est désactivé sur ce compte Claude</label>
      </div>
      <div data-show="simulated">
        <label>Scénario simulé</label>
        <select data-field="simulationScenario">${SCENARIOS.map((x) => `<option ${a.simulationScenario === x ? "selected" : ""}>${x}</option>`).join("")}</select>
      </div>
      <div class="row" style="margin-top:8px">
        <button class="small" data-action="saveAgent" data-role="${a.role}">Enregistrer</button>
        <button class="small secondary" data-action="verifyAgent" data-role="${a.role}">Vérifier</button>
      </div>
      ${a.lastCheck?.findings?.length ? `<ul class="findings">${a.lastCheck.findings.map((f) => `<li>${esc(f)}</li>`).join("")}</ul>` : ""}
    </div>`).join("");
  forms.querySelectorAll(".agent-form").forEach(syncAgentForm);
}

function syncAgentForm(form) {
  const mode = form.querySelector('[data-field="mode"]').value;
  form.querySelectorAll("[data-show]").forEach((el) => el.classList.toggle("hidden", el.dataset.show !== mode));
}

function renderRun(s) {
  const run = s.run;
  const pill = $("runPill");
  const st = run ? RUN[run.status] || [run.status, ""] : ["Aucune exécution", ""];
  pill.textContent = st[0];
  pill.className = "pill " + st[1];

  $("startBtn").disabled = !run || s.isRunning || ["completed", "archived"].includes(run.status) && !run.missions.some((m) => m.status === "pending");
  $("startBtn").textContent = run && run.status !== "ready" ? "Reprendre" : "Lancer";
  $("stopBtn").disabled = !s.isRunning;
  $("archiveBtn").disabled = !run || s.isRunning;
  $("checksBtn").disabled = !run || s.isRunning || !run.worktreePath;
  $("openWtBtn").disabled = !run || !run.worktreePath || !s.project?.editor?.path;
  $("integrateBtn").disabled = !run || s.isRunning || !run.worktreePath || run.integrated || !run.missions.some((m) => m.status === "done");
  $("integrateBtn").textContent = run?.integrated ? "Intégré" : "Intégrer dans le projet";
  $("copyReportBtn").disabled = !run;

  if (!run) {
    $("runDetail").textContent = "";
    $("missions").innerHTML = `<p class="muted">Importez un plan du Lead pour voir les missions.</p>`;
    $("checks").innerHTML = "";
    $("events").innerHTML = "";
    return;
  }
  $("runDetail").innerHTML = `<strong>${esc(run.objective)}</strong><br><span class="small">${esc(run.id)} · base ${esc(run.baseCommit.slice(0, 8))}${run.branch ? ` · copie de travail : <span class="path">${esc(run.worktreePath)}</span>` : ""}</span>${run.statusDetail ? `<br>${esc(run.statusDetail)}` : ""}`;

  const container = $("missions");
  const focused = container.contains(document.activeElement) ? document.activeElement : null;
  if (focused && focused.tagName === "TEXTAREA") return; // saisie d'un résultat en cours

  const byId = Object.fromEntries(run.missions.map((m) => [m.id, m]));
  const agents = Object.fromEntries(s.agents.map((a) => [a.role, a]));
  container.innerHTML = run.missions.map((m) => {
    const a = agents[m.role];
    const st = MISSION[m.status] || [m.status, ""];
    const deps = m.dependsOn.length ? "dépend de " + m.dependsOn.map((d) => `${esc(d)} (${esc((MISSION[byId[d]?.status] || ["?"])[0].toLowerCase())})`).join(", ") : "aucune dépendance";
    // Le relais manuel est proposé pour toute mission en pause (jamais pendant qu'une mission tourne).
    const pausedHere = ["waitingManual", "interrupted", "waitingQuota"].includes(m.status)
      || (m.status === "blocked" && !m.result && !(m.statusDetail || "").startsWith("Dépend"));
    const relay = pausedHere && !s.isRunning;
    return `<div class="mission ${m.status === "running" ? "running" : ""}">
      <div class="top"><span class="id">${esc(m.id)}</span><span class="title">${esc(m.title)}</span>${badge(st)}</div>
      <div class="meta"><span class="chip">${esc(a?.roleName || m.role)} · ${esc(a?.label || "")}</span> · ${deps}${m.corrects ? ` · corrige ${esc(m.corrects)}` : ""}${m.launches ? ` · ${m.launches} lancement(s)` : ""}</div>
      ${m.statusDetail ? `<div class="detail">${esc(m.statusDetail)}</div>` : ""}
      ${m.quotaResetText ? `<div class="detail"><strong>${esc(m.quotaResetText)}</strong></div>` : ""}
      ${m.result?.filesChanged?.length ? `<div class="meta">Fichiers : ${m.result.filesChanged.map(esc).join(", ")}</div>` : ""}
      <details><summary class="small">Critères d'acceptation</summary><ul class="acc">${m.acceptance.map((x) => `<li>${esc(x)}</li>`).join("")}</ul></details>
      ${m.logs?.length ? `<div class="meta">${m.logs.map((l) => `<a class="log-link" data-log="${esc(l)}">journal ${esc(l.split("-").slice(-2).join("-"))}</a>`).join("")}</div>` : ""}
      ${relay && run.worktreePath ? `<div class="relay">
        <div class="row">
          <button class="small secondary" data-action="copySheet" data-id="${esc(m.id)}">Copier la fiche de mission</button>
          <button class="small secondary" data-action="copyCommand" data-id="${esc(m.id)}">Copier la commande de session</button>
        </div>
        <textarea rows="4" data-result="${esc(m.id)}" placeholder="Collez ici le résultat de l'agent (bloc JSON unity-workshop/result@1)" spellcheck="false">${esc(relayDrafts[m.id] || "")}</textarea>
        <div class="row"><span class="grow"></span><button class="small" data-action="submitResult" data-id="${esc(m.id)}">Importer le résultat</button></div>
        <div data-result-errors="${esc(m.id)}">${relayErrors[m.id] || ""}</div>
      </div>` : ""}
    </div>`;
  }).join("");

  $("checks").innerHTML = run.checks.length
    ? `<table class="checks"><thead><tr><th>Catégorie</th><th>Vérification</th><th>État</th><th>Détail</th></tr></thead><tbody>${run.checks.map((c) => `
        <tr><td>${esc(CATEGORY[c.category] || c.category)}</td><td>${esc(c.label)}${c.logFile ? `<br><a class="log-link" data-log="${esc(c.logFile)}">journal</a>` : ""}</td>
        <td>${badge(CHECK[c.status] || [c.status, ""])}</td><td class="small">${esc(c.details)}${c.exitCode != null ? ` <span class="muted">(code ${c.exitCode})</span>` : ""}</td></tr>`).join("")}</tbody></table>
       <p class="muted small">Seules les lignes « Réussi » ont réellement été exécutées avec succès. « Indisponible » et « Non exécuté » ne valent pas réussite.</p>`
    : `<p class="muted">Les vérifications s'exécutent avant la mission QA et à la fin de l'exécution.</p>`;

  $("events").innerHTML = run.events.slice().reverse().map((e) => `<li><time>${fmtTime(e.at)}</time>${esc(e.message)}</li>`).join("");
}

// Bandeau « Prochaine étape » : une seule action conseillée, déduite de l'état.
function nextStep(s) {
  const p = s.project;
  const run = s.run;
  if (!p) return ["", "Choisissez un projet : ouvrez « Changer de projet ou d'éditeur » puis cliquez sur « Utiliser le projet de démonstration », ou indiquez le dossier de votre projet Unity."];
  if (!p.git.isRepo) return ["warn", "Ce projet n'est pas suivi par Git : cliquez sur « Initialiser Git » (Projet actif → Changer de projet). Le Workshop en a besoin pour isoler le travail des agents."];
  const noUnity = !p.editor.path ? "Unity est introuvable : installez Unity 6 depuis Unity Hub ou indiquez Unity.exe. En attendant, les vérifications Unity seront « Indisponible »." : "";
  if (!run || run.status === "archived")
    return [noUnity ? "warn" : "", "Cliquez sur « Copier le résumé du projet pour le Lead », collez-le dans ChatGPT avec votre consigne, puis collez sa réponse (plan JSON) et cliquez sur « Importer ».", noUnity];
  const agents = Object.fromEntries(s.agents.map((a) => [a.role, a]));
  const who = (m) => `${agents[m.role]?.label || m.role} (${agents[m.role]?.roleName || ""})`;
  const running = run.missions.find((m) => m.status === "running");
  if (s.isRunning) return ["", running ? `${running.id} est en cours avec ${who(running)}. Vous pouvez arrêter à tout moment : le travail déjà terminé est conservé.` : "Exécution en cours…"];
  if (run.status === "ready") return ["", "Le plan est importé. Vérifiez les missions et les agents, puis cliquez sur « Lancer ».", noUnity];
  const manual = run.missions.find((m) => m.status === "waitingManual");
  if (manual) return ["warn", `Relais manuel pour ${manual.id} (${who(manual)}) : « Copier la fiche de mission », « Copier la commande de session », lancez la session, puis collez le résultat de l'agent sous la mission.`];
  const quota = run.missions.find((m) => m.status === "waitingQuota");
  if (quota) return ["warn", `${quota.id} attend le quota de ${who(quota)}. ${quota.quotaResetText || "Le fournisseur n'a pas indiqué l'heure de réinitialisation."} Cliquez sur « Reprendre » quand le quota est disponible. Aucun autre compte n'est utilisé à sa place.`];
  const interrupted = run.missions.find((m) => m.status === "interrupted");
  if (interrupted || run.status === "paused") return ["warn", "L'exécution est en pause. Cliquez sur « Reprendre » : les missions terminées ne sont pas rejouées."];
  if (run.status === "blocked") return ["warn", "Une mission est bloquée. Cliquez sur « Copier le compte rendu pour le Lead » et collez-le dans ChatGPT : il peut proposer une correction ciblée (2 au maximum par mission) à importer avec la case « Plan de correction »."];
  if (run.status === "completed" && !run.integrated) {
    const failed = run.checks.some((c) => c.status === "failed");
    return [failed ? "warn" : "ok", failed
      ? "Terminé, mais une vérification a échoué (voir Résultats). Copiez le compte rendu pour le Lead : il peut demander une correction."
      : "Terminé. Copiez le compte rendu pour le Lead, cliquez sur « Essayer dans Unity » pour l'essai en jeu, puis « Intégrer dans le projet » si le résultat vous convient.", noUnity];
  }
  if (run.integrated) return ["ok", "Modifications intégrées dans le projet (sans commit : relisez-les dans Git). Cliquez sur « Archiver » pour préparer la prochaine consigne."];
  return ["", "Consultez les missions ci-dessous."];
}

function renderNextStep(s) {
  const [cls, text, note] = nextStep(s);
  const el = $("nextStep");
  el.className = "next-step " + (cls || "");
  el.innerHTML = `<span class="label">Prochaine étape</span><span>${esc(text)}${note ? `<span class="note">${esc(note)}</span>` : ""}</span>`;
}

async function refreshDiff(force = false) {
  const run = state?.run;
  if (!run || !run.worktreePath || state.isRunning) return;
  const key = run.id + ":" + run.events.length;
  if (!force && key === lastDiffKey) return;
  lastDiffKey = key;
  const { data } = await api("GET", "/run/diff");
  if (!data.available) return;
  $("diffStat").textContent = data.stat || "aucune modification";
  $("diffFiles").innerHTML = data.files.map((f) => `<li><span class="st">${esc(f.status)}</span>${esc(f.path)}</li>`).join("");
  $("diff").innerHTML = data.patch
    ? data.patch.split("\n").map((l) => {
        const cls = l.startsWith("diff --git") ? "file" : l.startsWith("@@") ? "hunk" : l.startsWith("+") && !l.startsWith("+++") ? "add" : l.startsWith("-") && !l.startsWith("---") ? "del" : "";
        return cls ? `<span class="${cls}">${esc(l)}</span>` : esc(l) + "\n";
      }).join("")
    : `<span class="muted">Aucune modification.</span>`;
}

async function refresh() {
  try {
    const { data } = await api("GET", "/state");
    state = data;
    renderProject(data);
    renderConnections(data);
    renderRun(data);
    renderNextStep(data);
    await refreshDiff();
  } catch (e) {
    console.error(e);
  }
}

function renderValidation(v, target) {
  const parts = [];
  if (v.errors?.length) parts.push(`<ul class="issues errors">${v.errors.map((i) => `<li><code>${esc(i.path)}</code> ${esc(i.message)}</li>`).join("")}</ul>`);
  if (v.warnings?.length) parts.push(`<ul class="issues warnings">${v.warnings.map((i) => `<li><code>${esc(i.path)}</code> ${esc(i.message)}</li>`).join("")}</ul>`);
  if (v.ok) parts.push(`<ul class="issues okmsg"><li>Plan valide : ${v.missions.map((m) => `${esc(m.id)} (${esc(m.roleName)}${m.dependsOn.length ? " ← " + m.dependsOn.map(esc).join(", ") : ""})`).join(" · ")}</li></ul>`);
  $(target).innerHTML = parts.join("");
}

// ------------------------------------------------------------------ actions

const actions = {
  async selectProject() {
    await api("POST", "/project/select", { path: $("projectPath").value });
    toast("Projet sélectionné.");
  },
  async prepareDemo() {
    toast("Préparation de la démo… (la génération de scène par Unity peut prendre quelques minutes)");
    const { data } = await api("POST", "/project/demo");
    toast(data.message);
  },
  async initGit() {
    if (!confirm("Initialiser un dépôt Git dans ce projet et committer son état actuel ?")) return;
    await api("POST", "/project/init-git");
    toast("Dépôt Git initialisé.");
  },
  async setUnity() {
    const { data } = await api("POST", "/unity/editor", { path: $("unityPath").value });
    toast(data.message);
  },
  async copyLeadInstructions() {
    const res = await fetch("/lead-instructions.txt");
    if (!res.ok) throw new Error("Instructions introuvables.");
    await copyText(await res.text());
    toast("Instructions copiées : collez-les dans les instructions d'un projet ChatGPT (ou au début d'une conversation).");
  },
  async copyBriefing() {
    const { data } = await api("GET", "/lead/briefing");
    await copyText(data);
    toast("Résumé copié : collez-le dans votre conversation ChatGPT avec votre consigne.");
  },
  async validatePlan() {
    const { data } = await api("POST", "/plan/validate", { text: $("planText").value, correction: $("isCorrection").checked });
    renderValidation(data, "planValidation");
  },
  async importPlan() {
    const { status, data } = await api("POST", "/plan/import", { text: $("planText").value, correction: $("isCorrection").checked });
    renderValidation(data, "planValidation");
    if (status === 200) {
      $("planText").value = "";
      toast(data.isCorrection ? "Correction importée : cliquez sur « Reprendre »." : "Plan importé : vérifiez les missions puis cliquez sur « Lancer ».");
    }
  },
  async start() {
    await api("POST", "/run/start");
    toast("Exécution lancée.");
  },
  async stop() {
    toast("Arrêt en cours…");
    await api("POST", "/run/stop");
    toast("Exécution arrêtée. Le travail enregistré est conservé.");
  },
  async archive() {
    if (!confirm("Archiver cette exécution ? Sa copie de travail et sa branche restent sur le disque.")) return;
    await api("POST", "/run/archive");
    lastDiffKey = "";
    $("diff").innerHTML = "";
    $("diffFiles").innerHTML = "";
    $("diffStat").textContent = "";
    toast("Exécution archivée.");
  },
  async checks() {
    toast("Vérifications en cours (Unity en mode batch)…");
    await api("POST", "/run/checks");
    toast("Vérifications terminées.");
    lastDiffKey = "";
  },
  async integrate() {
    if (!confirm("Appliquer le diff affiché dans votre projet ? Les fichiers seront modifiés mais pas committés. Vos modifications locales sont conservées.")) return;
    const { data } = await api("POST", "/run/integrate");
    toast(data.message);
  },
  async openWorktree() {
    const { data } = await api("POST", "/unity/open", { target: "worktree" });
    toast(data.message);
  },
  async copyReport() {
    const { data } = await api("GET", "/run/report");
    await copyText(data);
    toast("Compte rendu copié : collez-le dans la conversation du Lead.");
  },
  async copySheet(el) {
    const { data } = await api("GET", `/run/mission/${encodeURIComponent(el.dataset.id)}/sheet`);
    await copyText(data);
    toast("Fiche copiée : collez-la dans la session Claude de cet agent.");
  },
  async copyCommand(el) {
    const { data } = await api("GET", `/run/mission/${encodeURIComponent(el.dataset.id)}/command`);
    await copyText(data);
    toast("Commande PowerShell copiée : elle ouvre la session de cet agent dans la copie de travail.");
  },
  async submitResult(el) {
    const id = el.dataset.id;
    const text = document.querySelector(`[data-result="${CSS.escape(id)}"]`).value;
    const { status, data } = await api("POST", `/run/mission/${encodeURIComponent(id)}/result`, { text });
    if (status === 422) {
      relayErrors[id] = `<ul class="issues errors"><li>Résultat refusé, rien n'a été intégré.</li>${data.errors.map((i) => `<li><code>${esc(i.path)}</code> ${esc(i.message)}</li>`).join("")}</ul>`;
      return;
    }
    delete relayDrafts[id];
    delete relayErrors[id];
    document.activeElement?.blur();
    toast(data.message);
  },
  async saveAgent(el) {
    const form = el.closest(".agent-form");
    const get = (f) => form.querySelector(`[data-field="${f}"]`);
    const body = {
      mode: get("mode").value,
      configDir: get("configDir").value,
      expectedAccount: get("expectedAccount").value,
      extraUsageDisabledConfirmed: get("extraUsageDisabledConfirmed").checked,
      simulationScenario: get("simulationScenario").value,
    };
    const { data } = await api("POST", `/agents/${el.dataset.role}`, body);
    document.activeElement?.blur();
    toast(data.message);
  },
  async verifyAgent(el) {
    toast("Vérification de la connexion…");
    const { data } = await api("POST", `/agents/${el.dataset.role}/verify`);
    document.activeElement?.blur();
    toast(data.summary, data.state === "refused");
  },
  closeLog() {
    $("logDialog").close();
  },
};

document.addEventListener("click", async (ev) => {
  const log = ev.target.closest("[data-log]");
  if (log) {
    const res = await fetch("/api/run/logs/" + encodeURIComponent(log.dataset.log));
    $("logTitle").textContent = log.dataset.log;
    $("logContent").textContent = res.ok ? await res.text() : "Journal introuvable.";
    $("logDialog").showModal();
    return;
  }
  const el = ev.target.closest("[data-action]");
  if (!el || busy) return;
  const fn = actions[el.dataset.action];
  if (!fn) return;
  if (el.tagName === "A") ev.preventDefault();
  busy = true;
  el.disabled = true;
  try {
    await fn(el);
  } catch (e) {
    toast(e.message, true);
  } finally {
    busy = false;
    el.disabled = false;
    await refresh();
  }
});

document.addEventListener("input", (ev) => {
  if (ev.target.matches("[data-result]")) relayDrafts[ev.target.dataset.result] = ev.target.value;
});

document.addEventListener("change", (ev) => {
  if (ev.target.matches('[data-field="mode"]')) syncAgentForm(ev.target.closest(".agent-form"));
});

refresh();
setInterval(refresh, 2500);
