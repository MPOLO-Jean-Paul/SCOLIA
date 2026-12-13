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

## Contrôle du jumelage pendant la pagination

Le commit d659dcc introduit les pages révisionnées. Dans ScoliaClient.Cloud.cs et les deux répliques, le client vérifie en plus le maintien du jumelage avec la même école avant chaque requête et avant sauvegarde. Les deux suites de tests de catalogue simulent une perte d'autorisation au dernier contrôle. Une révocation distante reste indétectable hors réseau tant que le client n'a pas reçu de signal.

## Interfaces et distribution

Captures Avalonia Headless de connexion, récupération, nouveau compte et verrouillage avec données fictives. Le rapport mobile ne signale aucun débordement. Connexion, récupération et nouveau compte en 320 × 640, deuxième série en 820 × 760. Le scénario de verrouillage peut imposer sa propre taille. Dans MainWindow.axaml, migration de la propriété obsolète SystemDecorations vers WindowDecorations, valeur Full conservée.

Directory.Build.props et Scolia.Mobile.csproj indiquent 1.3.26, code Android 3642312. Le contrôle GitHub de comparaison à l'APK officiel était ignoré. Le journal Windows indique un paquet autonome sans APK. Avant publication, contrôler les signatures et chaînes de confiance APK, EXE et MSIX, les empreintes SHA-256, les mises à jour depuis 1.3.25, la préservation des données et la séparation client Store et hôte Windows.

## Conditions de recette restantes

- Valider sur D1 isolé les migrations, la restauration, les accès concurrents, les changements de compte et d'école, la révocation et la reprise réseau. Tester les anciennes copies chiffrées et le redémarrage hors ligne.
- Démontrer le fonctionnement multi-appareils serveur éteint, y compris connexion, écritures autorisées, journal incrémental, conflits, archivage, reprise après perte d'accusé et déduplication. Les copies de consultation ne suffisent pas.
- Achever la centralisation des paramètres, droits, licences, structures, dossiers et inscriptions, personnel, présences, discipline, cours, notes, résultats, délibérations, notifications et statistiques. Les frais, paiements, reçus et écritures comptables nécessitent des transactions métier et une preuve d'unicité après interruption.
- Vérifier sur appareils Android et HiOS les changements Wi-Fi et réseau mobile, veille, verrouillage, redémarrage, WorkManager, déconnexion, restrictions batterie et gestes tactiles. Aucun redémarrage automatique garanti après arrêt forcé.
- Mesurer à charge identique le démarrage, les grandes listes, les temps réseau, la mémoire, le processeur et la batterie avant et après optimisation. Étendre la recette visuelle aux autres écrans, thèmes et résolutions. Vérifier les relais, les dépendances, Keystore et DPAPI.
- SCOLIA_PRO_BILAN_ET_AMELIORATIONS.md absent de la copie de travail et des fichiers fournis accessibles. Confronter ce rapport au document dès disponibilité.

Aucune fusion, publication, modification DNS, licence ou secret. Aucune validation physique revendiquée.

## Recette complémentaire

- Les huit migrations ont réussi sur D1 local avec Wrangler 4.173.1. Les scripts deploy/cloudflare-central/scripts/test-catalog-local.sh et catalog-local.mjs reproduisent le scénario. Deux écoles fictives, deux appareils autorisés sur la première, 51 années et 101 promotions, identifiants distincts, révision 152 puis 153 après édition, 401 pour le poste révoqué et 200 pour le second. Aucun serveur scolaire utilisé dans ce scénario. La liaison D1 est locale, le gestionnaire HTTP tourne sous Node.
- Nouvelle compilation après correction de CA1068 et de la propriété de fenêtre obsolète. Bureau 815/815 en 35 s, serveur mobile 82/82 en 5 min 18 s. Tests web Vitest 36/36 et compilation Vite réussie. Ces durées proviennent de sessions de charge différente.
- Render indique le déploiement du 6 novembre 2026 de scolia-pro-relay comme actif. Les séries CPU, mémoire et nombre d'instances sont vides sur la fenêtre par défaut. Disponibilité non démontrée.
