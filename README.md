# Unity Workshop

[![CI](https://github.com/kazouux/kazouux/actions/workflows/ci.yml/badge.svg)](https://github.com/kazouux/kazouux/actions/workflows/ci.yml)

Atelier de création de jeux Unity piloté depuis une conversation ChatGPT (le **Lead**), avec trois agents Claude spécialisés :

| Rôle | Session | Travail |
|---|---|---|
| Lead | ChatGPT | Comprend la consigne, prépare un plan court, relit le compte rendu et le diff |
| Gameplay | Claude 1 | Mécaniques et systèmes de jeu en C# |
| Intégration Unity | Claude 2 | Scènes, prefabs, composants, via des scripts Editor idempotents |
| QA | Claude 3 | Relecture du diff et des journaux ; précise ce qui a réellement été testé |

Le Workshop est une application web locale (ASP.NET Core, .NET 10) qui gère le projet actif, les missions, les copies de travail Git, les vérifications Unity en mode batch et le diff. Il fonctionne **uniquement avec les quotas inclus dans vos abonnements** : voir [docs/FACTURATION.md](docs/FACTURATION.md).

> ⚠️ Ce dépôt GitHub est **public**. Le Workshop range toutes vos données privées (profils Claude, comptes, journaux, copies de travail) dans `%LOCALAPPDATA%\UnityWorkshop`, hors du dépôt. Ne copiez jamais ce dossier dans le dépôt.

## 1. Installer sur le PC (Windows 11)

```powershell
cd $HOME\Projets
git clone https://github.com/kazouux/kazouux.git
cd kazouux
git checkout claude/charming-dijkstra-5tz72a   # tant que la PR n'est pas fusionnée dans main
```

Pas encore de Git ? Téléchargez le dépôt en ZIP depuis GitHub (bouton **Code → Download ZIP**) et décompressez-le. L'installateur ajoutera Git ensuite.

Double-cliquez ensuite sur **`Installer Unity Workshop.cmd`**. Il installe gratuitement, avec `winget`, ce qui manque : Git et le SDK .NET 10 (obligatoires). Il propose aussi Unity Hub et Claude Code (installateur officiel, utile seulement pour automatiser les agents), puis crée un raccourci **Unity Workshop** sur le Bureau. Vous pouvez le relancer sans risque.

Dans Unity Hub, installez un éditeur **Unity 6 (6000.0.x)**. Le Workshop utilise automatiquement la version 6000.0 installée et aligne la démo dessus.

## 2. Démarrer

Double-cliquez sur le raccourci **Unity Workshop** du Bureau, ou sur `Unity Workshop.cmd` dans le dossier du dépôt. Équivalent en ligne de commande :

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Start-Workshop.ps1
```

Le navigateur s'ouvre sur <http://127.0.0.1:5178>, une adresse accessible uniquement depuis ce PC. Si le Workshop tourne déjà, le raccourci rouvre simplement le navigateur. Le bandeau **Prochaine étape** indique toujours quoi faire. Commencez par **Utiliser le projet de démonstration** ou indiquez le dossier d'un projet Unity existant. Le Workshop affiche la version du projet, l'éditeur détecté (ou vous laisse choisir `Unity.exe`), l'état Git et les connexions.

## 3. Associer les trois sessions Claude

Par défaut, les trois agents sont en **relais manuel** : le Workshop ne lance rien tout seul. Pour automatiser un agent avec son propre abonnement :

```powershell
.\scripts\New-ClaudeProfile.ps1 -Role gameplay      # connectez le compte Claude 1
.\scripts\New-ClaudeProfile.ps1 -Role integration   # connectez le compte Claude 2
.\scripts\New-ClaudeProfile.ps1 -Role qa            # connectez le compte Claude 3
```

Chaque profil est un dossier `CLAUDE_CONFIG_DIR` distinct, connecté avec la commande officielle `claude auth login --claudeai`. Le navigateur s'ouvre : connectez-vous avec le compte de **cet** agent. Utilisez une fenêtre privée si un autre compte est déjà connecté.

Puis, dans le Workshop, ouvrez **Connexions → Associer les sessions Claude**. Pour chaque agent : choisissez le mode « Claude Code », indiquez le dossier affiché par le script et, si vous le souhaitez, le compte attendu. Cochez la confirmation que l'usage supplémentaire payant est désactivé, puis cliquez sur **Vérifier**. L'automatisation n'est autorisée que si tout est vérifié. Sinon, l'état réel est affiché et le relais manuel reste disponible.

L'association est enregistrée et conservée au redémarrage. Si un quota est épuisé, la mission attend « En attente de quota » : **aucun autre compte n'est utilisé à sa place**.

## 4. Échanger avec le Lead (ChatGPT)

Une seule fois : cliquez sur **copier les instructions du Lead** (carte Lead — ChatGPT), puis collez-les dans les instructions d'un projet ChatGPT. Pas à pas : [docs/LEAD-CHATGPT.md](docs/LEAD-CHATGPT.md).

1. **Copier le résumé du projet pour le Lead**, puis collez-le dans votre conversation ChatGPT avec votre consigne, par exemple « Ajoute un dash au joueur avec un cooldown réglable dans l'Inspector ».
2. Le Lead répond avec un plan JSON. Collez sa réponse dans le Workshop, cliquez sur **Vérifier** (champs manquants et dépendances invalides sont signalés), puis sur **Importer**.
3. Cliquez sur **Lancer**. Pour un agent en relais manuel : **Copier la fiche de mission** et **Copier la commande de session**. La commande ouvre Claude Code avec le bon profil dans la copie de travail. Collez ensuite le résultat de l'agent dans le Workshop. Un résultat qui concerne une autre mission ou une autre version du projet est refusé.
4. **Copier le compte rendu pour le Lead**, puis collez-le dans la même conversation. Le Lead peut demander au plus deux corrections ciblées par mission (plan avec `"kind": "correction"`, case « Plan de correction »).
5. **Essayer dans Unity**, puis **Intégrer dans le projet** : le diff est appliqué sans commit, et vos modifications locales sont conservées.

Formats détaillés : [docs/FORMATS.md](docs/FORMATS.md).

## 5. Fonctionnement

- **Isolation** : chaque exécution travaille dans une copie de travail Git (`git worktree`) sur une branche `workshop/<id>`. Si le projet a des modifications locales, elles sont recopiées comme contexte et exclues du diff des agents. Le projet d'origine n'est modifié qu'au moment de l'intégration.
- **Séquentiel** : une exécution à la fois, une mission à la fois. Les opérations Unity sont sérialisées.
- **Reprise** : chaque mission est committée dans la copie de travail. Après un arrêt, un quota épuisé ou un redémarrage, **Reprendre** ne rejoue pas les missions terminées. Une mission interrompue reprend la même session Claude (`--resume`).
- **Vérifications** distinctes : fichiers modifiés, compilation C# (Unity en mode batch, code de sortie et journal), scripts Editor exécutés deux fois (idempotence), tests EditMode réellement exécutés, essai en jeu à faire par vous. Un test indisponible est affiché « Indisponible », jamais « Réussi ». Si le projet est ouvert dans Unity, la vérification est bloquée jusqu'à sa fermeture.
- **Agents automatisés** : `claude -p` avec des outils limités (lecture et édition de fichiers ; pas de shell), le dossier de profil de l'agent et un environnement débarrassé de toute clé API.

## 6. Liaison avec ChatGPT : état réel

| Intégration | État dans cette version |
|---|---|
| ChatGPT → Workshop | **Relais manuel** (copier-coller). Le mode développeur de ChatGPT accepte des connecteurs MCP, mais il exige un serveur HTTPS joignable depuis Internet (donc d'exposer ce PC) et sa disponibilité selon le forfait n'est pas claire dans la documentation d'OpenAI. Non activé. |
| Workshop → Claude 1/2/3 | Claude Code officiel (`claude -p`) avec un profil par abonnement, ou relais manuel. Testé dans le cloud contre un faux `claude` uniquement : à valider sur votre PC. |

## 7. Valider sous Windows

```powershell
.\scripts\Test-WorkshopWindows.ps1
```

Procédure courte et journal à remplir : [docs/VALIDATION-WINDOWS.md](docs/VALIDATION-WINDOWS.md).

## Développement

```powershell
dotnet test            # tests du Workshop (agents simulés, faux claude, faux Unity)
```

L'intégration continue (GitHub Actions, gratuite pour un dépôt public) lance ces tests sous Ubuntu et Windows. Sous Windows, elle vérifie aussi que les scripts PowerShell sont lisibles par Windows PowerShell 5.1 et que l'application démarre et prépare la démo. Elle n'a ni Unity ni compte Claude : ces validations restent à faire sur votre PC.

| Dossier | Contenu |
|---|---|
| `src/UnityWorkshop` | Application web (API + interface en français dans `wwwroot`) |
| `tests/UnityWorkshop.Tests` | Tests xUnit, faux exécutable `claude` dans `tests/fakes` |
| `demo/WorkshopDemo` | Projet Unity de démonstration (joueur contrôlable, générateur de scène) |
| `demo/scenarios/dash` | Plan d'exemple et solution de référence utilisée par les agents simulés |
| `scripts` | Scripts PowerShell : installation, démarrage, profils Claude, validation |
| `Unity Workshop.cmd`, `Installer Unity Workshop.cmd` | Lanceurs en double-clic |
| `config/workshop.example.json` | Configuration d'exemple sans secret (le Workshop écrit la vraie dans `%LOCALAPPDATA%\UnityWorkshop\workshop.local.json`) |

Limites de la V1 : un projet actif et une exécution à la fois ; pas de connecteur ChatGPT automatique ; le mode Claude Code n'a pas encore été validé avec de vrais abonnements.
