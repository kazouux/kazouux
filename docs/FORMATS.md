# Formats échangés

Le Workshop échange deux formats JSON avec le Lead et les agents. Il les extrait automatiquement d'une réponse collée, y compris si le bloc ```json est entouré de texte.

## Plan du Lead — `unity-workshop/plan@1`

```json
{
  "format": "unity-workshop/plan@1",
  "baseCommit": "commit indiqué dans le résumé du projet",
  "objective": "Ajouter un dash au joueur avec un cooldown réglable dans l'Inspector",
  "missions": [
    {
      "id": "M1",
      "role": "gameplay",
      "title": "Implémenter le dash",
      "objective": "…",
      "context": "…",
      "files": ["Assets/Scripts/PlayerDash.cs"],
      "dependsOn": [],
      "acceptance": ["Critère vérifiable"]
    }
  ]
}
```

| Champ | Obligatoire | Règle |
|---|---|---|
| `format` | oui | `unity-workshop/plan@1` |
| `objective` | oui | texte |
| `baseCommit` | recommandé | sinon avertissement ; s'il diffère du commit actuel, avertissement |
| `missions[].id` | oui | unique, lettres, chiffres, `-`, `_` |
| `missions[].role` | oui | `gameplay`, `integration` ou `qa` |
| `missions[].title`, `objective` | oui | texte |
| `missions[].context` | oui | texte (peut être court) |
| `missions[].files` | oui | liste de chemins relatifs (peut être vide) |
| `missions[].dependsOn` | oui | liste d'identifiants existants, sans cycle |
| `missions[].acceptance` | oui | au moins un critère |

Exemple complet : [`demo/scenarios/dash/plan.example.json`](../demo/scenarios/dash/plan.example.json).

### Correction ciblée

Même format, avec `"kind": "correction"` et, dans chaque mission, `"corrects": "M1"`. Au plus **2 corrections** par mission d'origine. Le `baseCommit` doit être celui de l'exécution en cours. Une correction réussie débloque les missions qui dépendaient de la mission corrigée.

## Résultat d'un agent — `unity-workshop/result@1`

```json
{
  "format": "unity-workshop/result@1",
  "runId": "R20261210-140537",
  "missionId": "M1",
  "baseCommit": "commit de base de l'exécution",
  "status": "done",
  "summary": "Ce qui a été fait",
  "filesChanged": ["Assets/Scripts/PlayerDash.cs"],
  "checks": [{ "name": "Relecture", "status": "passed", "details": "…" }],
  "editorMethods": ["WorkshopDemo.EditorTools.Workshop.DashSetup.Apply"],
  "notes": "…"
}
```

- `status` : `done`, `blocked` ou `failed`.
- `checks[].status` : `passed`, `failed` ou `not_run`. Ces vérifications sont **déclarées par l'agent** et présentées comme telles. Elles ne remplacent pas celles exécutées par le Workshop.
- `editorMethods` (rôle Intégration) : méthodes statiques que le Workshop exécute **deux fois** en mode batch pour vérifier qu'elles sont idempotentes.
- Un résultat dont `runId`, `missionId` ou `baseCommit` ne correspond pas est **refusé avant intégration**.

La fiche de mission (bouton « Copier la fiche ») contient déjà ce bloc pré-rempli.
