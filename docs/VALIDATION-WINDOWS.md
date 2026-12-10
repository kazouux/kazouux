# Validation sous Windows

Durée : environ 20 minutes. Une vérification n'est consignée comme réussie que si elle a réellement été exécutée.

## 1. Vérifications automatiques

```powershell
cd $HOME\Projets\kazouux
powershell -ExecutionPolicy Bypass -File .\scripts\Test-WorkshopWindows.ps1
# ou, si Unity n'est pas détecté :
powershell -ExecutionPolicy Bypass -File .\scripts\Test-WorkshopWindows.ps1 -UnityExe "C:\Program Files\Unity\Hub\Editor\<version>\Editor\Unity.exe"
```

Le script vérifie Git, .NET 10, Claude Code et les tests du Workshop. Il détecte Unity, lit l'état de connexion des trois profils (sans lancer de session) puis, sur une copie de la démo :

1. génère la scène : compilation C# et `DemoSceneBuilder.Build` en mode batch ;
2. applique la solution de référence du dash et exécute `DashSetup.Apply` deux fois (idempotence) ;
3. exécute les tests EditMode et lit le fichier de résultats.

Rapport : `%LOCALAPPDATA%\UnityWorkshop\validation\validation-<date>.md`. Ce dossier est privé : ne le poussez pas sur GitHub.

## 2. Vérifications dans le Workshop

| # | Étape | Attendu |
|---|---|---|
| 1 | Double-clic sur `Unity Workshop.cmd` (ou le raccourci du Bureau) | Le navigateur s'ouvre sur http://127.0.0.1:5178 ; un second double-clic rouvre simplement le navigateur |
| 2 | Projet actif → « Utiliser le projet de démonstration » | Version 6000.0.x, éditeur détecté, Git propre, scène générée |
| 3 | `.\scripts\New-ClaudeProfile.ps1 -Role gameplay`, puis `integration`, puis `qa`, chacun avec son compte | `claude auth status` affiche une connexion claude.ai et le dossier du profil |
| 4 | Connexions → associer chaque agent (mode Claude Code, dossier, confirmation de facturation) → Vérifier | « Automatisation autorisée » pour chacun, ou état réel affiché |
| 5 | « Copier le résumé » → ChatGPT : « Ajoute un dash au joueur avec un cooldown réglable dans l'Inspector » → coller le plan → Importer | 3 missions, dépendances M1 → M2 → M3 |
| 6 | Lancer | M1, M2, M3 terminées ; compilation, scripts Editor et tests « Réussi » |
| 7 | « Essayer dans Unity » → Play → Maj | Le joueur fait un dash ; « Dash : recharge… » s'affiche |
| 8 | Inspector → PlayerDash → Cooldown = 3, Maj deux fois | Le second dash est refusé tant que les 3 s ne sont pas écoulées |
| 9 | Copier le compte rendu → ChatGPT | Le Lead relit le résultat et le diff |
| 10 | Intégrer dans le projet | Fichiers appliqués, non committés, modifications locales conservées |

Pour tester sans consommer de quota, mettez les trois agents en mode « Simulé » à l'étape 4 : le scénario « normal » applique la solution de référence du dash.

## 3. Journal de validation (à remplir)

| Vérification | Exécutée ? | Résultat | Remarque |
|---|---|---|---|
| Détection d'Unity | | | |
| Lancement du Workshop | | | |
| Association Claude 1 / 2 / 3 | | | |
| Compilation de la démo | | | |
| Tests EditMode | | | |
| Essai du dash en jeu | | | |
| Cooldown réglable dans l'Inspector | | | |
