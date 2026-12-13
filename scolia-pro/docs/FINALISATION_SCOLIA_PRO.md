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

## Catalogues centraux sur la base du commit CI 6c8d75c

Vérification Git sur la base fa2e90e. Pour #249, 30 fichiers sur 33 identiques. Pour #250, 17 sur 19 identiques. Contrôle inverse des correctifs réussi dans les fichiers partagés OfflineStore.cs, RemoteConnection.cs et Shell.cs. La branche par défaut d782d58 est antérieure.

- Dans deploy/cloudflare-central, migration 0008_catalog_revisions.sql, src/index.mjs et README.md. Révision par école et lecture transactionnelle de chaque page avec sa révision. Tests auth-sync.test.mjs et catalog-revisions.test.mjs.
- Dans src/Scolia.Bureau/Api, CentralAcademicCatalogClient.cs, CentralAcademicCatalogReplica.cs et CentralPromotionReplica.cs. Parcours des pages avec vérification du compte, des droits locaux, des curseurs et de la révision. Un échec conserve la copie antérieure sauf refus d'accès. Contrôle global des codes dupliqués.
- Dans tests/Scolia.Bureau.Tests, CentralAcademicCatalogClientTests.cs et CentralPromotionReplicaTests.cs. Cas de 51 années et 101 promotions, puis mutation concurrente et vérification de la copie conservée.

Sous Linux, SDK 10.0.405, 815 tests Bureau réussis en 20 s. Node 24, 65 tests réussis dont migration SQLite en mémoire. Python, 28 tests de schéma réussis. Durées de tests uniquement, aucun gain applicatif mesuré. Chaque catalogue est cohérent séparément. Les pages sont réunies en mémoire et un conflit impose de recommencer la lecture. Aucun déploiement D1 ni essai sur téléphone physique.
