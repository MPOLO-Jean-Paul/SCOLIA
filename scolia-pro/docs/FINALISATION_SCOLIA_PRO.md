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

## Web et tests d'intégration

Le lot 1ba821a consolide le jumelage et les essais D1. Après une collision de compilation sur SCOLIA.pdb, l'exécution séquentielle du projet Scolia.Tests a réussi sous Linux, 626/626 en 24 min 45 s. Pendant cette suite, la mémoire résidente du processus de test relevée par ps a évolué de 1 234 596 Kio à 3 min 53 s à 3 897 880 Kio à 18 min 40 s, puis 4 397 436 Kio à 22 min 48 s. Ce relevé ne sépare pas les allocations des tests et celles des services. Reproduire avec profilage avant de conclure sur la mémoire du client ou du serveur.

La première tentative Playwright a été interrompue car la sortie de compilation de l'API ne contenait pas le site Vite. Après copie du site, 32/33 parcours réussis. Le focus du mot de passe était parfois demandé avant la réactivation du champ. Dans web/src/pages/Auth.tsx, le focus est désormais rétabli après rendu, sans défilement. La saisie est de nouveau masquée lors du verrouillage et sa commande d'affichage est suspendue. Dans e2e/tests/parcours.spec.ts, vérification du masquage en plus du test du verrou serveur existant. Aucun changement de la durée du verrouillage ni du nombre de tentatives.

Dernière passe sur base temporaire vierge avec Chromium et API Debug locale précompilée au lieu de Release. Compilation Vite réussie, Vitest 36/36, compilation API sans erreur ni avertissement, Playwright 33/33 en 2,4 minutes. Le scénario de verrouillage et les trois formats de paiement ont réussi. Le total des sept suites locales est de 1 685 tests, hors simulations Bash et scénario Wrangler. Les essais ne constituent pas une homologation des opérations financières hors ligne.

Pour retrouver le dernier lot et les références complètes, exécuter `git log --oneline fa2e90e..HEAD` sur la branche de travail. Aucun nouveau workflow GitHub déclenché par ces commits locaux.

## Reprise de l’autonomie et cadre métier

Base locale de ce lot 6bd2e5d sur la branche de la PR #252. Le nouveau [cadre métier](CADRE_METIER_CENTRAL.md) couvre l’ensemble des modules de la mission et précise l’autorité actuelle, les dépendances et les conditions de migration. Il détaille les règles à reprendre en priorité pour les écritures financières.

- Connexion et déverrouillage Windows et Android dans Pages.cs, LockScreen.cs, Shell.cs, ScoliaClient.cs, ScoliaClient.Cloud.cs et CentralPairingClient.cs. Après indisponibilité du serveur historique, confirmation du titulaire par Cloudflare sur un appareil jumelé et un compte déjà connu. Un refus reçu est conservé par compte, école et origine. Une coupure utilise le mot de passe enregistré localement. Une liaison relais expirée laisse accéder au compte et aux données locales autorisées.
- Confirmation Cloudflare dans deploy/cloudflare-central/src/identity.mjs et index.mjs. Relecture du compte, compteur d’essais D1, même école et même rôle, vérification du mot de passe et vérification finale de l’appareil et des droits.
- Sections dans Administration.cs, CentralSectionReplica.cs, OfflineStore.cs et OfflineDatabase.cs. Ajout des commandes de consultation, d’actualisation, de modification et de retrait explicite d’une saisie en conflit. Les saisies restent en attente jusqu’à confirmation. L’invalidation des pages ordinaires conserve la file de sections existante. La réplique détecte un changement de compte ou de génération pendant une requête, et refuse l’édition issue d’une vue devenue ancienne.
- Correction dans deploy/cloudflare-central/src/sections.mjs. D1 local a renvoyé 5 dans meta.changes après le commit d’un unique événement, en incluant les écritures des déclencheurs. La réponse de l’API utilise désormais la preuve de l’événement engagé. La même instruction d’écriture revérifie l’école, le compte, l’appareil, le rôle et la révision des permissions.
- Les suites Worker et schémas donnent 66/66 et 28/28. La recette Wrangler locale avec les huit migrations, deux écoles, deux appareils à clés distinctes et aucune instance du serveur historique a réussi. Elle couvre la confirmation du mot de passe, la limite partagée après cinq échecs, le rejet des périmètres incohérents, la perte d’accusé, le rejeu confirmé, le conflit et la révocation. Les tests natifs ajoutés portent sur la confirmation, la conservation du refus après réouverture, la conservation de la file et le rejet d’une édition ou d’un arbitrage périmé.

La recette Wrangler appelle le gestionnaire Worker depuis Node sur une liaison D1 locale. Le client natif doit encore être validé sur un Worker de préproduction, notamment pour le budget d’exécution du contrôle PBKDF2, la reprise Android après redémarrage et le changement de réseau. Les signatures et les appareils physiques restent à vérifier. Ce lot n’introduit aucune écriture centrale de paiements, inscriptions ou notes et ne bascule pas leurs autorités historiques.

Compilation finale du client partagé sous Linux avec .NET 10.0.405 et exécution Bureau 818/818 en 10 s. Aucun gain applicatif mesuré pendant ce lot. Aucun nouveau déploiement ni workflow distant.

## Création autonome du calendrier central

Lot du 14 décembre 2026 à partir de b313f19. Configuration → Années scolaires → Nouvelle année centrale ajoute une création dans SQLite avec une clé stable. La copie centrale affiche les saisies en attente et les conflits. Le client retire une création à réception d’un accusé correspondant à l’école, à l’opération et à l’année. Un utilisateur peut retirer explicitement une saisie refusée. L’envoi emprunte le cycle central existant et respecte le compte, le jumelage, le droit local de gestion et la licence de lecture.

- Worker dans deploy/cloudflare-central/src/academic-years.mjs et index.mjs. Migration additive 0009_academic_year_create.sql. L’année, les périodes, la révision, l’accusé et le journal sont écrits par la même transaction. Le moteur calcule les échéances au passage de décembre, de février et des années bissextiles. La création ne remplace pas une année courante existante.
- Client natif dans CentralAcademicYearOutbox.cs, CentralAcademicCatalogClient.cs, ScoliaClient.Cloud.cs, OfflineStore.cs, Administration.cs et Shell.cs. La file est distincte des copies de consultation, et l’envoi utilise le même identifiant après perte d’accusé ou redémarrage.
- Vérifications dans CentralAcademicYearOutboxTests.cs, academic-year-transactions.test.mjs, auth-sync.test.mjs et scripts/catalog-local.mjs. 820 tests Bureau sous Linux avec .NET 10.0.405, 67 tests Node et SQLite. Les neuf migrations ont réussi avec Wrangler 4.173.1 en D1 local. La recette couvre deux envois simultanés, un conflit entre appareils, l’isolation entre écoles, la conservation de l’année courante, la révision du catalogue et février en année bissextile. Un test SQLite annule la création entière quand l’accusé ne peut pas être enregistré. Aucune mesure de gain applicatif dans ce lot.

Les années créées sont utilisables dans le catalogue central. Reconfiguration des échéances, bascule d’année courante, clôture, copie des promotions et des frais, et intégration aux écritures scolaires et comptables restent à migrer. La recette Cloudflare de préproduction et les tests physiques Android et Windows restent ouverts.

## Synchronisation du catalogue sur Vercel

Le lot `65e68b2` part de la version Android 1.3.28. La [PR #258](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/258) ajoute une fonction Vercel et un stockage Turso libSQL qui réutilisent le protocole central de SCOLIA. Le jumelage s’effectue depuis un compte de gestion déjà connecté. La preuve est contrôlée contre l’identité de l’établissement et le compte de cette session. La copie SQLite chiffrée du téléphone et la reprise Android existantes conservent les opérations pendant les coupures.

- `deploy/api/central.js` et `deploy/vercel-central/central.js` adaptent les requêtes paramétrées et les transactions du protocole. Les écritures de sections et de création d’années sont validées par la base centrale. Les promotions et les périodes sont consultables.
- `deploy/vercel-central/migrate.js` et `bootstrap.js` préparent le schéma et importent, à partir d’une sauvegarde en lecture seule, le catalogue et un compte de secrétariat sélectionné. L’import conserve les identifiants et refuse un établissement déjà initialisé. Le guide décrit la simulation qui annule la transaction, puis le jumelage. [Guide de préproduction](../deploy/vercel-central/README.md)
- `ScoliaEndpoints.cs`, `CentralPairingClient.cs`, `ScoliaClient.Cloud.cs`, `Administration.cs`, `Shell.cs` et `SyncWorker.cs` relient l’origine HTTPS approuvée au compte ouvert, lancent la préparation du téléphone et reprennent les erreurs réseau temporaires. Les réglages d’origine restent facultatifs.

Sous Linux, les 822 tests Bureau, les 67 tests du protocole, les 17 tests de schéma et les quatre scénarios libSQL ont réussi. Ils couvrent deux appareils, la perte d’accusé, le rejeu, le conflit, la reprise après réouverture, l’isolation, la révocation et l’import atomique. L’API .NET a compilé sans erreur ni avertissement. La CI Vercel et la compilation et le démarrage sur émulateur Android 16 ont réussi sur le commit du lot. [CI Vercel](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50452504926) · [Recette Android 16](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50452558564)

La fonction et la base restent à mettre en service dans un projet Vercel de préproduction avec Turso. La validation sur téléphone physique et les mesures de performances restent ouvertes. Les dossiers d’apprenants, les inscriptions, les paiements, les reçus, la comptabilité, le personnel, les présences, les notes et les délibérations relèvent encore de la base historique. Aucun établissement réel et aucun paquet distribué n’ont été modifiés par ce lot.

## Reprise autonome et révocation du catalogue central

Suite de la [PR #258](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/258), à partir de `7fe3f8e`. Un cycle au premier plan ou dans WorkManager utilise une seule session d’appareil pour les sections, les années et les promotions de l’année courante. Les files de sections et de créations d’années progressent par lots bornés. Les opérations restantes déclenchent une reprise. Une licence locale en lecture seule suspend les envois en conservant la file. Une saisie de section définitivement refusée par le serveur remonte comme conflit et laisse les autres saisies progresser.

- `ScoliaClient.Cloud.cs`, `Shell.cs`, `SyncWorker.cs`, `CentralSectionReplica.cs` et `CentralAcademicYearOutbox.cs` contrôlent le compte, l’école, le jumelage et les droits pendant la reprise. Ces contrôles précèdent l’envoi et l’application des réponses.
- `OfflineStore.cs` et `CentralCatalogAccess.cs` conservent un marqueur d’invalidation par compte, école et origine. Un refus connu masque les anciennes copies confirmées, y compris après réautorisation, et conserve les identifiants des saisies en attente. La prochaine synchronisation reconstruit la copie des sections à partir de son journal. Les répliques du calendrier et des promotions remplacent leurs anciennes données à réception d’un instantané vide révisionné.
- `deploy/cloudflare-central/src/authorized-account.mjs`, `index.mjs` et `sections.mjs` vérifient l’autorisation dans la même lecture transactionnelle que la page. Une révocation intervenue après l’autorisation initiale interdit ainsi de renvoyer la page. La recette libSQL modifie les droits à ce moment précis pour les trois routes.
- 72 tests Node, dont 5 scénarios libSQL, et 28 tests Python de schéma réussis. Recette Wrangler D1 locale réussie avec neuf migrations, deux écoles, plusieurs appareils, 51 années et 101 promotions. Les 826 tests Bureau ont réussi sous .NET 10.0.405. Ils couvrent aussi les files bornées, le refus métier, la conservation des saisies après révocation et l’instantané vide.

La révocation distante prend effet sur la copie lorsqu’elle est connue de l’appareil. Les dossiers d’apprenants et les écritures scolaires et financières restent sur le serveur historique. Ils nécessitent une reprise des droits et des transactions d’inscription avant une bascule. Turso et Vercel restent à valider en préproduction. Les essais n’utilisent que des données fictives. Aucun gain de performance applicative ni validation sur appareil physique n’est revendiqué.

## Candidat Android 1.3.29

- Dans `SyncWorker.cs`, le cycle central réussi conserve sa cadence même quand le serveur historique est éteint. Les opérations historiques en attente et les échecs temporaires conservent leurs propres reprises.
- Le test des prises en charge en mode séparé repris depuis `b3fc49b` conserve le contrôle des dossiers préexistants et de la nouvelle prise en charge. L’assertion utilise la surcharge xUnit prévue, ce qui résout l’erreur bloquante signalée dans la [CI de la PR #258](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50475200267).
- La version du client, le seuil de mise à jour Android et les notes sont alignés. Le workflow limite la distribution à l’APK Android et à son SHA-256, après contrôle du certificat officiel et comparaison avec l’APK installé de la version précédente.

Le raccordement de Vercel–Turso et la validation physique restent des opérations distinctes. Le candidat laisse l’option d’origine centrale désactivée tant que l’établissement ne l’a pas configurée et approuvée.

Le candidat `924f8e4` a passé les 826 tests Bureau, les 83 tests du projet Mobile, les 626 tests métier et la recette Android 16 sur émulateur. La recette générale a ensuite signalé son scénario du menu. Il demandait un nouveau chargement depuis l’onglet déjà actif. La recette corrigée lance le chargement depuis un autre écran, bloque la réponse fictive, puis vérifie que le menu reste utilisable et que sa réouverture persiste à la fin de la requête. La vérification Avalonia Headless locale a réussi. Le code du client distribué est identique pour ce contrôle. [Recette Android 16](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50484260971) · [Rapport des suites générales](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50484260895)

La compilation de la Console propriétaire signale une référence à `Platform` absente de son propre projet Core. Cette référence a été introduite dans le composant tactile partagé en 1.3.28. La Console propriétaire dispose de sa propre distribution. [Contrôles de la Console](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50485058974)

Android 1.3.29 a été publiée depuis `d405cca6b3aec1f4089b2bf6de3e23a12fed3935`. Le job de distribution a confirmé le même identifiant d’application et le même certificat qu’en 1.3.28, avec un passage de `versionCode` de 3657248 à 3664083. Les deux fichiers publics sont l’APK et son fichier SHA-256. Le contrôle `sha256sum -c` sur le téléchargement a confirmé l’empreinte `67e07961d4e6a719ac98142e6b1cd182cca3fb2d55e4696bf0ff413170880838`. Le numéro par défaut et le seuil du script ont ensuite été alignés sur 3664083 pour les prochaines compilations. [Distribution Android](https://github.com/MPOLO-Jean-Paul/SCOLIA/releases/tag/scolia-pro-v1.3.29) · [Workflow de signature](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50485058905)

## Progression Android, pointage et registre des apprenants

Le lot de la [PR #260](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/260) part de `15741e0`, après la publication Android 1.3.29. Le commit `4bcd3a7` rend la progression lisible sur une ligne dédiée et introduit l’accès au pointage web depuis le client natif. Le lot suivant ajoute le registre par mois d’inscription et le classeur réimportable.

- `Scolia.Mobile/UpdateBar.cs`, `AndroidAppUpdates.cs` et `UpdateCompletionPolicy.cs` réservent un espace au bas de l’écran pour le téléchargement, l’attente du Wi-Fi et la vérification de la mise à jour. L’espace s’adapte aux dimensions et à la taille du texte. La recette Android vérifie le clic confirmé, le geste annulé, le survol et les états de la progression. Les captures inspectées en 320 × 640 et avec texte agrandi montrent la ligne sous les commandes. La recette sur émulateur a réussi aussi après l’ajout du registre dans `7130576`. [Captures Android 16](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50491315060) · [Recette après l’ajout du registre](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50514753337)
- `SchoolPortal.cs`, `ScoliaEndpoints.cs`, `Shell.cs`, `StaffAttendance.cs`, `TeacherSpace.cs` et `CurriculumTeaching.cs` ouvrent le portail HTTPS de l’établissement pour le pointage personnel. Le parcours web contrôle le compte lié au personnel, la localisation et l’heure côté serveur. `StaffAttendanceService.cs` prépare un aperçu daté et applique le cumul des trois retards sur la semaine complète. `SyncWorker.cs` prépare une copie chiffrée autorisée. `CloudOperationRules.cs` empêche de rejouer un ancien pointage personnel à une date différente.
- `StudentService.cs` applique le mois calendaire d’inscription en base avant la pagination. Le client Avalonia et `web/src/pages/Students.tsx` le combinent avec la promotion. `OfflineStudentSearch.cs` et `OfflineReplica.cs` utilisent les dates de la copie SQLite, retrouvent celles des anciens index dans les fiches déjà téléchargées si elles existent et signalent la couverture incomplète.
- `LegacyImportService.cs` exporte l’intégralité des inscriptions sélectionnées de l’année courante dans un classeur Excel ordonné par promotion, date et identité. Le format conserve les matricules internes et les champs du dossier. Il est lisible par **Données → Importation du classeur**, avec simulation et application transactionnelle. Les matricules existants sont conservés et un autre libellé d’année est refusé. Les photos, évaluations, paiements et autres données de l’établissement relèvent de la sauvegarde SCOLIA. Le téléchargement Excel requiert l’API de l’établissement et les autorisations des dossiers et du paramétrage.

Les 630 tests de l’API ont réussi, dont l’export pour une promotion et toutes les promotions, les limites du mois, la pagination, l’accès authentifié, le réimport dans une seconde base SQLite fictive et le rejeu sans doublon. Les 829 tests Bureau couvrent aussi le filtre après réouverture de la copie locale et la lecture des dates dans les anciennes fiches. La compilation web, les 36 tests Vitest et les 34 parcours Playwright sous Chromium ont réussi, dont le filtre combiné, sa réinitialisation et l’affichage du registre à 320 et 390 pixels. Un contrôle Chromium supplémentaire confirme que le bouton télécharge bien un fichier XLSX. Les 29 tests ciblés de la progression mobile et les 72 tests Node du service central ont réussi pour le lot de pointage. Les workflows généraux de `4bcd3a7` ont compilé Android et Windows. [Workflow SCOLIA Pro](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50491315033)

Les premières recettes Chromium locales avaient conservé l’inscription automatique des établissements. Les trois profils fictifs sont restés en attente dans leur copie de test, sans confirmation du service de licences. `e2e/playwright.config.ts` désactive désormais cet enregistrement pour le serveur de test, comme le workflow GitHub le faisait déjà. Les quatre parcours ciblés ont de nouveau réussi avec ce réglage.

La régression de compilation de la Console signalée dans le lot 1.3.29 provenait d’une dépendance du composant partagé `TouchFeedback.cs` vers la classe `Platform` propre à Pro. Le composant utilise désormais la préférence fournie par chaque application hôte. Pro transmet les réglages de l’application et du système dans `MainView.axaml.cs`. Les commandes de la Console fournissaient déjà ces deux réglages. La compilation locale de la Console et ses 48 tests réussissent avec le Worker SQLite fictif. La recette Avalonia Headless a passé 2 234 contrôles de stabilité des cartes, de glissement, de clic confirmé et de retour visuel sur mobile et bureau. Les builds Windows, Android et la recette sur émulateur de la Console ont réussi sur `5d72046`, ainsi que la recette Android 16 de Pro. [Workflow de la Console](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50515782821) · [Recette Android 16](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50515782883)

Les essais locaux confirment la consultation de la copie préparée du pointage sans serveur historique. Le pointage web nécessite une connexion au portail configuré et l’autorisation de localisation. Le déploiement Vercel–Turso de l’API centrale et la recette sur appareils physiques restent à réaliser. Le projet web observé est sous Vercel Authentication. La revue automatique a refusé la création ou la réutilisation d’un lien temporaire de partage pour le contrôle de santé. La validation de ce déploiement requiert un accès de préproduction autorisé. Les écritures historiques des apprenants, des inscriptions, des paiements, des reçus, de la comptabilité et des modules pédagogiques continuent de dépendre de leur autorité métier en attendant leur migration centrale.

Aucun gain de performance applicative mesuré, aucune distribution officielle et aucun changement de configuration de production pendant ce lot.

## Comptes et base commune avec SCOLIA Web

Le domaine `scolia.jp-services.org` est associé à la branche `feat/scolia-web-vercel-pwa-20261215` du projet Vercel `scolia-pro-web`. Le portail gère les comptes, les sessions et leurs droits par établissement dans PostgreSQL. L’environnement de production utilise la même variable serveur sensible `DATABASE_URL` que l’aperçu. [Déploiements du projet](https://vercel.com/mpolo-jean-pauls-projects/scolia-pro-web/deployments)

L’entrée **Compte central** ouvre le formulaire Avalonia depuis l’installation, le jumelage ou les options de connexion. L’utilisateur saisit l’identifiant de l’établissement, l’e-mail et le mot de passe de SCOLIA Web. Le client appelle directement les actions existantes `login`, `learner-search` et `logout` sur l’origine de l’API dédiée. Le serveur réutilise les règles de SCOLIA Web pour vérifier le compte, limiter les essais et appliquer les droits et le périmètre de l’établissement. [État de l’API de production](https://scolia-pro-web-mpolo-jean-pauls-projects.vercel.app/api/health)

La session centrale est conservée en mémoire dans un client HTTP dédié. Le client ne suit pas les redirections et utilise le cookie de session scolaire. Le mot de passe est retiré de l’écran dès l’envoi. La fermeture de l’espace et le dépassement du délai d’inactivité abandonnent la session et ses résultats. L’écran garde la dernière recherche en mémoire quand le réseau tombe et retire les résultats si le serveur refuse l’accès.

La recherche est une première opération native sur la base partagée. La persistance SQLite après redémarrage, la synchronisation des écritures, le pointage individuel côté central et le raccordement des autres modules restent à réaliser. Les données et opérations du serveur historique doivent être rapprochées par établissement, avec leurs identifiants et leurs règles de validation, avant toute bascule de production.

Les 835 tests Bureau et 61 contrôles Avalonia Headless ont réussi. Les réponses HTTP fictives couvrent la session, la recherche, la déconnexion, les refus du serveur et la redirection Vercel. Les captures de 320 × 300 à 412 × 892 vérifient l’accès au formulaire natif sans navigateur, le retour au jumelage et les libellés sur petit écran.

Le déploiement de production `dpl_9ZzfymfGdCPwcQJNMwHCv2UMpvW7` est issu du commit `5be2f7a` de la branche `feat/web-api-native-production`. Son proxy Next.js expose les trois actions natives et l’état de l’API. Le contrôle public confirme HTTP 200 pour PostgreSQL, 401 avant authentification, 403 pour une autre origine et 404 pour les routes financières et les pages web. Le domaine historique du portail reste associé à la branche web d’aperçu. Son contrôle public confirme la protection Vercel.

La recette du client avec un compte fictif bout en bout sur une base isolée et l’installation sur des appareils physiques restent à vérifier. [Commit du déploiement API](https://github.com/MPOLO-Jean-Paul/SCOLIA/commit/5be2f7a2d1c3312ef90215e77d09e86fe17ca34a)

## Candidat Android 1.3.30

La recette Android 16 de `0284c06` a lancé l’application sur émulateur, ouvert le formulaire local **Compte central** et contrôlé la progression des mises à jour et l’adaptation de l’écran. [Recette Android 16](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50548172527)

`Directory.Build.props`, `Scolia.Mobile.csproj` et `publier-android.sh` définissent la version 1.3.30 et un code minimal supérieur à celui de la 1.3.29. Le workflow `scolia-natif.yml` prépare une distribution Android seule. L’APK officiel doit passer le contrôle de sa signature, la comparaison avec l’APK précédent et la vérification SHA-256 avant diffusion. [Notes de version](RELEASE_1.3.30.md)

Le client HTTP natif a été compilé pour une recette locale contre les routes HTTPS de l’API `5be2f7a`, avec les 28 migrations appliquées à un PostgreSQL 17 isolé. Deux établissements fictifs ont utilisé la même adresse de secrétariat. La recherche simultanée n’a renvoyé que l’apprenant de l’établissement associé à chaque session. Un compte enseignant a reçu un refus de recherche. La déconnexion et la révocation du compte ont fermé l’accès. Aucun serveur scolaire historique ne tournait pendant cette recette. Le test n’a utilisé aucune donnée scolaire réelle.

La [PR #260](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/260) intègre la version Android dans `a3c5311`. Ce commit contient le même arbre Git que celui validé par la [recette Android 16 de la 1.3.30](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50550928580). Le retour visuel au clic confirmé, le geste annulé, le survol et les variantes de progression ont été contrôlés sur émulateur. L’installation sur un appareil physique reste à vérifier.

La suite générale de la PR a réussi avec 835 tests Bureau, 88 tests Mobile, 630 tests métier et API et 34 parcours Playwright. Les contrôles de navigation et de composants Avalonia de la PR et de la branche de livraison ont également réussi. [Suite générale](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50550928623) · [Suite native de la PR](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50550928584)

## Publication Android 1.3.30

La version stable a été publiée depuis `a3c53111cd6fc24ed8f7c5e7a021084b60930204` le 19 décembre 2026 à 23 h 42 UTC. La comparaison des APK a confirmé l’identifiant `com.jpservices.scolia`, le même certificat que la version 1.3.29 et un passage de `versionCode` de 3664083 à 3664754. Les deux fichiers publics sont l’APK et son empreinte SHA-256. [Distribution Android](https://github.com/MPOLO-Jean-Paul/SCOLIA/releases/tag/scolia-pro-v1.3.30) · [Contrôle du certificat et de la compatibilité](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50552497965/job/155991577340)

Le SHA-256 `df32ab00324012443766a14c7035145c6ad056e3ffb91463220d66b3a657a01b` a été calculé sur l’APK téléchargé et correspond au fichier publié et à l’API GitHub. Le sélecteur de mises à jour compilé depuis le code de l’application a reconnu l’APK comme mise à jour de la 1.3.29 et l’a écarté lorsque la version installée était déjà la 1.3.30. L’API Vercel de production a répondu HTTP 200 au contrôle de santé après la publication.

L’aperçu Vercel de la PR native a signalé l’absence de son répertoire Web, qui appartient à la branche de l’API. Le workflow de distribution a également signalé l’absence du certificat Authenticode Windows. La publication Android a réussi. L’installation de l’APK signé sur un appareil physique et la recette de la synchronisation intégrale des dossiers scolaires restent à réaliser. Aucun gain de performance n’a été mesuré pendant ce lot de distribution. [Job de publication](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50552497965/job/155992798065)

## Candidat Android 1.3.31

- Le registre historique expose les effectifs calculés avant pagination. Le service applique les filtres de la liste aux compteurs. La copie locale calcule le détail sur les dossiers disponibles et conserve le signalement d’une copie partielle. Le registre central utilise PostgreSQL avec une lecture transactionnelle pour les résultats et les effectifs.
- « Exporter le classeur » est disponible dans Apprenants et Données. Le sélecteur du système choisit le fichier de destination. Le classeur ne passe pas par le dossier privé des documents SCOLIA. Le registre central réutilise le format réimportable des promotions, apprenants et inscriptions de l’année.
- « Pointage » s’ouvre dans Avalonia. La configuration de la zone utilise les règles Web existantes et requiert le mot de passe administrateur. Android demande la localisation précise lors de l’action, et le serveur valide à nouveau la zone avant l’écriture. Les notes conservent leurs autorisations habituelles.
- Les essais HTTPS sur PostgreSQL 17 ont vérifié deux établissements fictifs, les effectifs 54/52/2 sur deux pages, le classeur XLSX, l’isolation, les rôles et les refus de pointage hors zone. Ils ont confirmé qu’un changement de position entre le contrôle initial et l’enregistrement est refusé et qu’un nouveau clic ne duplique pas le pointage.

Le sélecteur Android et la localisation réelle restent à vérifier sur téléphone physique. La publication est conditionnée par les contrôles Android et la signature officielle.

Le client Avalonia de recette a chargé le registre et le pointage à 360 × 760 auprès de l’API HTTPS fictive. Les captures ont confirmé la visibilité des filtres et de l’export. Le changement de promotion a affiché deux dossiers et l’effectif correspondant. L’export a été transmis à un fichier choisi par le sélecteur de recette. Le parcours Android emploie le sélecteur de documents du système.

Dans une base SQLite de recette vide, l’import du classeur issu de PostgreSQL a recréé 54 dossiers, avec 52 et 2 inscriptions dans les deux promotions. La simulation et la réimportation du registre historique ont également réussi. L’API centrale `5b86cc4` est déployée sur Vercel (`dpl_EU6Dd5NpQynZM4hAdDEfgaoUu8nH`). Les nouvelles routes ont répondu HTTP 401 sans session, l’état HTTP 200 et le portail Web historique HTTP 302 sous sa protection. [Commit de l’API](https://github.com/MPOLO-Jean-Paul/SCOLIA/commit/5b86cc45769b6a435918916011b7e1f6a6f253c9)

La [PR #261](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/261) a intégré `d16e971` dans `23d9447`. Le contenu Git du commit fusionné est identique à celui testé sur Android 16. [Recette Android 16](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50579383943) · [Workflow de distribution](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50580335597)

La suite générale de la 1.3.31 a réussi avec 835 tests Bureau, 88 tests Mobile, 630 tests métier et API et 34 parcours Playwright. La recette Android 16 a également réussi après la fusion. Aucun gain de performance chiffré n’a été mesuré dans ce lot. [Suite générale](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50579384209) · [Recette Android 16 après fusion](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50580335581)

## Publication Android 1.3.31

La 1.3.31 stable a été publiée le 20 décembre 2026 à 04 h 49 UTC depuis le commit `23d94477cf457cd6d35f4175cf288b30ef53924b`. Le workflow a confirmé `com.jpservices.scolia`, le même certificat que la 1.3.30 et un `versionCode` de 3665061 contre 3664754. La distribution contient l’APK Android et son fichier SHA-256. Le job Windows signale l’absence du certificat Authenticode de l’éditeur. [Version stable](https://github.com/MPOLO-Jean-Paul/SCOLIA/releases/tag/scolia-pro-v1.3.31) · [Vérification de la signature](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50580335597/job/156078116292) · [Publication](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50580335597/job/156079012095)

L’empreinte de l’APK téléchargé correspond au fichier SHA-256 et aux métadonnées GitHub (`baa0d03021c2fe51364f16d4f595ec895d9a70f918657df82261a2ed7bfe5be7`). Le sélecteur de mises à jour de SCOLIA a choisi cet APK depuis la 1.3.30 et a confirmé qu’aucune mise à jour supplémentaire n’était proposée depuis la 1.3.31.

## Reprise Android et versements partiels

Le client Android vérifie le délai d’inactivité au retour au premier plan. Une reprise dans le délai conserve l’écran et diffère les actualisations de présentation jusqu’à une interaction. Le délai configuré continue de protéger les sessions. Le verrou s’affiche au-dessus du traitement en cours. Après déverrouillage, la page, sa position et ses formulaires sont conservés. Le formulaire de connexion centrale reste ouvert pendant la consultation sans session.

Dans **Apprenants**, le filtre **A versé, même partiellement** utilise les versements des reçus validés, affectés à l’échéance sélectionnée. Les lignes indiquent le montant versé et le reste de l’échéance. Les autres filtres conservent leur sens. Lorsqu’un même versement vise plusieurs échéances, le serveur l’affecte aux frais sélectionnés du plus ancien au plus récent. Les copies locales d’un filtre de paiement sont signalées comme telles.

La recette Avalonia Headless a réussi sur 70 contrôles, dont le retour court, le verrou pendant un traitement et la conservation d’un montant saisi après déverrouillage. Les trois tests du registre et des filtres ont réussi sur SQLite. La recette vérifie l’ordre des affectations de septembre à novembre, un versement de 10 sur une échéance de 50, l’effectif correspondant et le retrait du versement après annulation du reçu.

## Candidat Android 1.3.32

Les corrections de reprise après inactivité et de filtre des versements partiels sont réunies dans la PR #262. Le candidat prépare une distribution Android seule. Le filtre de versement utilise la nouvelle réponse du serveur SCOLIA de l’établissement, y compris lorsque ce serveur est hébergé par l’application Android. [PR #262](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/262) · [Notes de version](RELEASE_1.3.32.md)

## Publication Android 1.3.32

La 1.3.32 stable a été publiée le 20 décembre 2026 à 06 h 01 UTC depuis `073ffe5a334212dbf18e95facd1f2adb3b748a4f`. Le contrôle de signature a confirmé la compatibilité avec l’APK officiel précédent. La publication contient l’APK Android et son fichier SHA-256. Le job Windows signale l’absence du certificat Authenticode de l’éditeur. [Version stable](https://github.com/MPOLO-Jean-Paul/SCOLIA/releases/tag/scolia-pro-v1.3.32) · [Signature Android](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50586215166/job/156096722594) · [Publication](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50586215166/job/156097882325)

L’empreinte de l’APK téléchargé est `3ae4fb35146f09c35978a3858ae7280c5349ae45b86676ef201552a42c03ec41`. Elle correspond aux métadonnées GitHub et au fichier SHA-256. Le sélecteur de mises à jour a trouvé la 1.3.32 depuis la 1.3.31. La recette Android 16 du candidat a réussi sur émulateur. [Recette Android 16](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50585457585)

## Classeur réimportable avec paiements

Dans **Données → Exporter le classeur**, l’application demande le format 2. Le registre contient les promotions, les dossiers, les inscriptions, les frais et les reçus de l’année courante. Depuis **Apprenants**, le filtre de promotion et de mois d’inscription détermine les dossiers retenus et leurs reçus. Le sélecteur du système enregistre le fichier à l’emplacement choisi.

- **PAIEMENTS** conserve le numéro, la date, le mode, la référence, le payeur, le caissier, le montant et l’état du reçu. Un reçu annulé garde son historique.
- **AFFECTATIONS** relie chaque montant à son échéance ou à son frais ponctuel. **FRAIS** et **CATEGORIES** permettent de reconstituer les tarifs nécessaires au calcul des soldes.
- L’import SQLite simule puis valide l’ensemble dans une transaction. Il vérifie notamment la devise, l’année, l’identité, les totaux et les arrêtés de caisse. Un reçu identique est reconnu à la réimportation. Un numéro, un code ou un identifiant déjà utilisé par un autre reçu bloque l’import.
- Les versions précédentes du registre et les classeurs V79 restent lisibles. Un client qui demande le format historique continue de le recevoir. Les droits de lecture des paiements déterminent l’inclusion des reçus. L’import de reçus vérifie les droits d’encaissement et, si nécessaire, d’annulation.

Côté natif, la modification touche `LegacyImportService.cs`, `LegacyImportService.Finance.cs`, `EffectivePermissions.cs`, la route XLSX dans `ScoliaEndpoints.cs`, les actions de `Operations.cs` et `Students.cs`, `SharedSchoolClient.cs` et les essais `StudentRegistryTests.cs`. Côté Vercel, `web-next/lib/native-registry.ts` produit le même format dans un instantané PostgreSQL isolé par établissement. Les frais ponctuels PostgreSQL reçoivent une catégorie à l’export pour rester visibles dans le compte après import SQLite.

Les essais ciblés SQLite ont vérifié le registre historique, les filtres et l’export suivi d’un import avec deux reçus et trois affectations. Ils ont confirmé le maintien des versements partiels et des annulations, le rejet d’un écart de montant et l’absence de doublon. Le contrôle TypeScript et la politique de l’API native ont réussi. La recette PostgreSQL a couvert deux établissements fictifs, les droits d’export, les filtres, les frais ponctuels et la compatibilité des clients précédents.

Le classeur porte sur l’année courante et les dossiers retenus. La sauvegarde SCOLIA reste nécessaire pour les photos, notes scolaires, prises en charge, autres écritures comptables et historiques complets. Le fichier XLSX de PostgreSQL est réimportable sur un serveur SCOLIA avec SQLite. Le lot d’export et d’import SQLite a été préparé pour validation. L’import PostgreSQL est décrit ci-dessous. Aucune mesure de performance ni validation sur appareil physique n’a été réalisée pour ce lot.

La recette d’interopérabilité a importé le classeur PostgreSQL dans une base SQLite neuve. Elle a retrouvé le matricule `000351`, la promotion, deux reçus, trois affectations, le frais d’examen et un total encaissé de 60 CDF. La seconde importation a créé zéro dossier et zéro reçu. [Commit de l’export PostgreSQL](https://github.com/MPOLO-Jean-Paul/SCOLIA/commit/613557762894012c39fc1ac9c3bab91bf24c62ba)

Les changements sont en revue dans les PR #263 et #264. Sur le commit natif `0739b53afd0a2393edd1611c227f5880e6102a24`, les 13 tests ciblés ont réussi, ainsi que la compilation et la recette sur émulateur Android 16. Le workflow Web général a échoué avant l’export. Son scénario de connexion attendait HTTP 401 alors que la plateforme de recette était encore à initialiser et a renvoyé HTTP 423. La recette dédiée au classeur a vérifié la plateforme initialisée et l’import SQLite séparément. [PR native #263](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/263) · [PR centrale #264](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/264) · [Recette Android 16](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50617250733) · [Workflow Web général](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50617253209)

## Import du classeur dans SCOLIA central

L’administrateur ouvre **Apprenants → Importer Excel** dans le client natif connecté au compte central. Le sélecteur de fichiers du système ouvre le classeur. Un aperçu indique les promotions, dossiers, inscriptions, frais, reçus et affectations à créer. Les reçus déjà présents sont comptés séparément. La confirmation transmet le même fichier à l’API. La session centrale est vérifiée à nouveau dans la transaction.

L’API prend en charge les classeurs **SCOLIA Registre 2** exportés depuis le serveur natif ou PostgreSQL. La devise, l’année scolaire courante et le calendrier doivent correspondre à l’établissement cible. Les montants sont comparés en centimes et les encaissements, affectations et compteurs sont enregistrés dans les tables financières PostgreSQL. Le verrou partagé avec la caisse protège les écritures simultanées. Une discordance, un reçu en double avec des valeurs différentes ou une date qui contredit un arrêté de caisse annule l’ensemble de l’opération.

La migration additive `029_registry_workbook.sql` conserve les champs de dossier et de sortie présents dans le classeur et permet de restituer les modes de règlement Banque et Autre. La simulation annule sa transaction. Les formules, les fichiers hors format et les archives dépassant les limites de lecture sont refusés. Les données existantes restent prioritaires en cas de conflit. Le format couvre le registre de l’année courante et ses reçus. Les prises en charge et les autres composants d’une sauvegarde complète restent hors du classeur. Les mutations de promotions historiques qui rendent une affectation incompatible demandent une résolution avant l’import.

Le client modifie `SharedSchoolClient.cs`, `SharedSchoolViewModel.cs`, `SharedSchoolView.axaml` et `Shell.cs`. Les vérifications de contrat sont dans `SharedSchoolClientTests.cs`. Le serveur ajoute la route `web-next/app/api/registry-import/route.ts`, le lecteur `registry-spreadsheet.ts`, la validation `read-registry-workbook.ts`, la restauration `restore-registry-workbook.ts` et une recette isolée dans le workflow Web. [PR native #263](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/263) · [PR centrale #264](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/264) · [Commit PostgreSQL](https://github.com/MPOLO-Jean-Paul/SCOLIA/commit/3a50fd55d93e638f2d27474914f0336be41538f8)

Les 837 tests Bureau et les 13 tests ciblés du registre, des filtres et de l’import ont réussi localement. La vérification TypeScript a réussi sur les chemins modifiés et leurs dépendances. L’essai HTTP sur PostgreSQL 17 fictif a confirmé l’aperçu sans écriture, la conservation des soldes, le journal d’annulation, le refus sur arrêté de caisse et la protection entre établissements. Deux confirmations simultanées ont inscrit un seul jeu de reçus. Un classeur réellement exporté par le serveur SQLite a été importé dans une autre base PostgreSQL fictive, réexporté, puis réimporté sans créer de doublon. Le matricule, les deux reçus et les trois affectations ont été comparés.

La migration a été appliquée sur les bases de recette uniquement. La mise en service nécessite la migration de la base centrale, le déploiement de l’API et une distribution native compatible. La version Android publique reste la 1.3.32. Aucune mesure de performance ni validation sur appareil physique n’a été réalisée pour ce lot.

### Présence des feuilles de paiement à l’export

La 1.3.32 publique produit le format « SCOLIA REGISTRE 1 » avec les promotions et les apprenants. Dans le correctif, un export avec paiements demande le format 2 et vérifie la présence de **PAIEMENTS** et **AFFECTATIONS** avant de proposer l’enregistrement sur l’appareil. Les deux feuilles gardent leurs titres lorsque la sélection ne contient aucun reçu. Une réponse d’un ancien serveur sans ces feuilles déclenche un message au lieu d’enregistrer un fichier incomplet. Une demande du format 2 avec un compte dépourvu du droit de lire les reçus est refusée par le serveur natif. L’export des dossiers reste disponible dans ce cas avec une confirmation explicite et le nom `registre-apprenants-sans-paiements.xlsx`.

Le client vérifie la présence des feuilles pour la connexion au serveur natif et à SCOLIA central. Les 11 tests ciblés du client et les 14 tests du registre, des filtres et de l’import ont réussi. Ils couvrent les rôles, un registre sans encaissement et une réponse historique qui renvoie seulement les dossiers. Le changement est suivi dans la [PR native #263](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/263).

## Validation du parcours Excel pour Android 1.3.33

L’audit Avalonia Headless a couvert le registre, la simulation et la confirmation avec un compte fictif. Sur la capture initiale à 360 px, le titre d’effectif se repliait au-dessus de deux commandes séparées. Le bilan d’import apparaissait comme un bloc de texte dans les filtres. Les commandes Excel sont maintenant alignées, les panneaux sélectionnés sont soulignés, le titre d’effectif reste indépendant des actions et la simulation dispose d’un panneau avec le nom du fichier et le bilan. Les actions du classeur mesurent 48 unités et la confirmation se replie à 320 px. Les captures à 320 et 360 px ont été lues. Elles vérifient la disposition avec un jeu fictif. La recette sur appareil physique reste à effectuer.

La 1.3.33 prépare uniquement la distribution Android. Le workflow compare le certificat et le code de version à ceux de l’APK précédent et vérifie le fichier SHA-256 avant la publication. [Notes de version](RELEASE_1.3.33.md)

## Audit général des parcours natifs pour Android 1.3.35

L’audit est parti de la [1.3.34 officielle](https://github.com/MPOLO-Jean-Paul/SCOLIA/releases/tag/scolia-pro-v1.3.34), issue de la [PR #265](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/265). La recette Avalonia utilise quatre comptes fictifs représentant le secrétariat, la comptabilité, la promotion et l’enseignement. Les parcours couvrent l’accès aux modules selon le compte, l’accueil, les dossiers, les encaissements et reçus, les réglages, les notes et les contrôles de navigation. La recette officielle ajoute les scénarios de gestion séparée, le texte agrandi, les actions au clic et la reprise après verrouillage.

| Incohérence observée | Correction | Fichiers principaux |
| --- | --- | --- |
| Le retour Android quittait l’écran avec un filtre ouvert. La flèche des paramètres et le retour système suivaient des chemins différents. | Retour commun aux deux commandes. Le filtre reste appliqué et son icône indique son état. | `PhoneHeaderSearch.cs`, `Shell.cs`, `MainView.axaml.cs`, `PhoneFrame.axaml` |
| Ouvrir un dossier puis revenir en arrière ramenait la liste en haut. | Le cadre natif mémorise la position de chaque page de l’historique. Le défilement du lecteur prime sur une restauration différée. | `PhoneFrame.axaml.cs` |
| La barre d’actualisation annonçait des données à jour même quand la requête échouait. | Commande commune aux barres et aux actions des pages, avec un message correspondant au résultat et à la disponibilité du réseau. | `PageViewModel.cs`, `Shell.cs` |
| À 320 px, le texte de la promotion était coupé au milieu du mot et la commande Excel comprimait le bilan. | Mise en page adaptative des filtres et du bilan, avec une largeur complète sur les écrans étroits. | `StudentsView.axaml` |
| Dans SCOLIA central, la pagination ou le classeur pouvait utiliser une sélection différente de l’effectif affiché. | L’interface signale les modifications à appliquer. La pagination et l’export filtré utilisent la sélection appliquée. L’export annuel garde sa portée et les filtres se réinitialisent avec une seule commande. | `SharedSchoolViewModel.cs`, `SharedSchoolView.axaml` |

Les tests de non-régression couvrent la fermeture du filtre, le retour d’un dossier, la conservation de la position et l’échec d’une actualisation. Un transport fictif vérifie les paramètres du classeur et de la pagination du registre central. Les permissions et les règles de paiement et de pointage restent portées par les API existantes. Aucun gain de performance n’a été mesuré. La validation sur téléphone physique et la recette prolongée hors connexion restent à réaliser. [Notes de version](RELEASE_1.3.35.md)

Les 12 scénarios initiaux sur quatre comptes et trois formats ont terminé sans échec ni débordement horizontal signalé. La lecture des captures a détecté la coupure du libellé de la promotion malgré ces résultats. Le contrôle du candidat vérifie en plus la disposition des sélecteurs et la position de lecture au retour d’un dossier. Le point de santé public de l’API centrale a répondu `200` pendant l’audit.

### Vérifications du candidat

| Vérification | Résultat |
| --- | --- |
| Suite du client natif | 848 tests réussis |
| Suite métier complète | 633 tests réussis sur des bases fictives |
| Démarrage, mise à jour, confidentialité Android | 72 tests ciblés réussis |
| Registre et réimportation | 3 tests ciblés réussis, également compris dans la suite métier |
| Rendus et commandes Avalonia | 12 scénarios réussis pour quatre rôles à 320 × 640, 390 × 844 en thème sombre et 1 024 × 768 sur bureau |
| Suite de qualité native GitHub du candidat | [Tâche Avalonia réussie](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50780265282) |
| Démarrage, défilement et reprise sur émulateur Android 16 | [Workflow réussi](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50780265566) |
| Dépendances du client natif | Aucun paquet vulnérable signalé par NuGet lors de la vérification |

Le candidat `3b3824e` et le commit de fusion `45bc9fa` ont le même arbre Git. [PR #267](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/267)

Sur la capture du registre à 1 024 × 768 avec une taille de texte de 120 %, les sélecteurs Windows « Sexe » et « Paiement » coupent encore une partie du libellé affiché. La recette géométrique détecte les débordements hors de l’écran. La lecture des captures reste nécessaire pour repérer les textes coupés à l’intérieur d’un contrôle.

### Distribution officielle

La 1.3.35 Android a été publiée le 21 décembre 2026 à 11 h 03 UTC sur le canal stable, depuis le commit `45bc9fa6a2e25d5275c42d1263907e5e062ac67c`. GitHub Actions a vérifié la signature de l’APK et sa compatibilité avec la 1.3.34. Le circuit Windows a échoué à l’étape de signature Authenticode. La distribution publique comprend uniquement l’APK Android et son fichier d’empreinte. [Version 1.3.35](https://github.com/MPOLO-Jean-Paul/SCOLIA/releases/tag/scolia-pro-v1.3.35) · [Workflow de distribution](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50782065745)

Le téléchargement de 130 731 818 octets correspond à l’empreinte publiée par GitHub et au fichier `.sha256`. Le lecteur du flux officiel sélectionne la 1.3.35 depuis la 1.3.34 et ne repropose pas le même paquet après la mise à jour. SHA-256 `c4f711d5cdf46ca15855977ae709b2d7bff5e27cdc7177553fc99c968ee13dee`. [APK Android](https://github.com/MPOLO-Jean-Paul/SCOLIA/releases/download/scolia-pro-v1.3.35/SCOLIA_Pro_1.3.35_Android.apk)

## Interfaces natives et recherche

L’accueil mobile, la barre d’actions, les onglets et les feuilles utilisent des angles plus sobres et des séparations communes. La recherche générale dispose des mêmes raccourcis et lignes de résultats sur Android et sur bureau. Sur ordinateur, le champ reste dans la barre de commandes depuis l’accueil. Le registre des apprenants regroupe l’effectif, les filtres et l’export dans un panneau de commandes. Les sélecteurs Sexe et Paiement ont été élargis pour rendre les libellés lisibles avec le texte agrandi. Dans les réglages d’apparence, les couleurs se réorganisent sur les écrans étroits en gardant leurs noms lisibles.

Les réglages et les fonctionnalités apparaissent dès la saisie. Les suggestions de dossiers utilisent l’index chiffré déjà disponible pour le compte. Les résultats du serveur remplacent les suggestions locales quand la vérification aboutit. Les requêtes devenues obsolètes sont annulées dans la recherche générale, le registre et l’encaissement. La recherche de reçus respecte le droit de lecture sur le serveur comme dans le client.

| Mesure sur la saisie « police » | Avant | Après |
| --- | --- | --- |
| Médiane avant disponibilité des suggestions | 183,73 ms | 0,05 ms |
| 95e percentile | 184,54 ms | 0,28 ms |

Mesure avec Avalonia Headless, 20 saisies après échauffement sur le même environnement. Elle couvre la disponibilité des résultats de réglages pour l’interface. Le rendu physique, le temps de réponse réseau et la première lecture d’un registre local volumineux suivent d’autres délais. Le test de transport utilise un serveur fictif qui retarde une réponse pour vérifier que les commandes locales s’affichent et qu’une ancienne réponse reste hors des résultats.

### Distribution officielle Android 1.3.36

Publication le 21 décembre 2026 à 12 h 48 UTC depuis le commit `88637721948f98ab9b7d9802c06be29fee8fe840`. La comparaison de l’APK signé avec la 1.3.35 et la publication Android ont réussi. La signature Authenticode Windows a échoué pendant le même workflow. La distribution publique comprend l’APK Android et son fichier d’empreinte. L’émulateur Android 16 a réussi le scénario de démarrage et de reprise du candidat `1a7c800`. [PR #268](https://github.com/MPOLO-Jean-Paul/SCOLIA/pull/268) · [Distribution](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50799256529) · [Recette Android 16](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/50799232221)

Le fichier téléchargé de 130 735 914 octets correspond au SHA-256 publié `7142943eb078f9993fa5155630ec87cddbef53517b387bf6158776e36e6bb6e6`. Le lecteur du flux officiel sélectionne la 1.3.36 depuis la 1.3.35 et s’arrête quand la 1.3.36 est déjà installée. [APK Android](https://github.com/MPOLO-Jean-Paul/SCOLIA/releases/download/scolia-pro-v1.3.36/SCOLIA_Pro_1.3.36_Android.apk)

## En-tête des cartes d’accès

Le générateur PDF du téléphone dessinait la direction et la division d’un seul tenant. Avec l’en-tête d’exemple, cette ligne recouvrait le QR et dépassait le cadre de 13,5 mm. Les cartes commencent par l’établissement puis le pays, le ministère, la direction, la division et les coordonnées configurées. Les PDF du téléphone et du bureau réservent chacun une colonne entre le logo et le QR. La zone d’identité laisse une marge au second logo. Les dimensions ISO ID-1 et la grille de huit cartes par A4 sont conservées.

`CardDesign.cs` fixe l’ordre des mentions et les limites communes. `SkiaDocumentService.cs` mesure chaque ligne de l’en-tête et ajuste le bloc à sa largeur et à sa hauteur. `StudentCardPdf.cs` et `CardWordWriter.cs` reprennent l’ordre et les marges. `CardGeneratorManifest.cs` identifie la disposition V7 et permet au client de signaler un serveur doté d’une disposition antérieure.

Les quatre PDF générés avec des apprenants et coordonnées de démonstration ont été contrôlés par extraction des positions du texte et inspection du rendu. Les mentions figurent dans l’ordre attendu. La marge minimale mesurée entre le texte et le QR est de 2,8 mm sur ces exemples. Le contrôle couvre le modèle officiel et un en-tête long sur les deux générateurs. Aucun temps de génération comparatif n’a été mesuré. Le rendu dans Microsoft Word, l’impression physique et la recette sur appareil demeurent à vérifier. Les PDF existants doivent être régénérés avec le moteur V7.

Sous .NET 10.0.405, 60 tests ciblés ont réussi. Les 14 tests de documents du serveur mobile, les 26 tests métier, API et mise en page concernés et les 20 tests du client couvrent notamment les deux moteurs PDF, l’ordre des mentions dans Word et l’identifiant annoncé par le serveur. Si les cartes sont produites par un appareil distant, mettre à jour cet hôte et le client avec la disposition V7 avant de régénérer le PDF.
