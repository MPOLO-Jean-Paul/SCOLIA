# SCOLIA Pro — recette du 13 décembre 2026

Candidat 1.3.26 non publié. PR ouvertes en brouillon, têtes contrôlées sur GitHub.

| PR | Commit | Workflows réussis |
|---|---|---|
| #248 tactile | c4a5d0f | 9/9 |
| #249 Windows | e9b69f1 | 6/6 |
| #250 catalogue | fc3a09c | 7/7 |
| #251 mobile et catalogue | 5e1bf7b | 7/7 |
| #252 intégration | fa2e90e | 5/6 |

Historique direct #248 → #251 → #252. Les reprises de #249 et #250 doivent aussi être vérifiées fonctionnellement. Le run 49074433915 a réussi les jobs compilation/tests, application Android et paquet Windows sur la base. Ces résultats ne certifient ni les signatures de distribution ni les modifications suivantes.

## Reprise de la compilation Flutter

Run 49074433881, job 150955081053. Résolution Kotlin 2.2.20 et 2.2.0 impossible avant démarrage Android. Le répertoire de validation n'a donc pas été produit. Dans `.github/workflows/scolia-flutter-device.yml`, une seule reprise après 20 secondes sur erreurs ciblées. Les échecs persistants restent bloquants. Vérifier sur GitHub et sur Android 16.
Simulation Bash locale réussie pour succès immédiat, reprise réussie, panne persistante et erreur hors périmètre.
