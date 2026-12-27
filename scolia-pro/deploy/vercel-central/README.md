# SCOLIA central sur Vercel

Ce guide décrit la recette du protocole central historique sur Turso. Le partage des comptes et des données avec SCOLIA Web cible le PostgreSQL du portail existant. [État du raccordement web et natif](../../docs/FINALISATION_SCOLIA_PRO.md#comptes-et-base-commune-avec-scolia-web)

Une fonction Vercel expose le protocole central SCOLIA sur HTTPS. Turso, relié au projet Vercel, conserve le catalogue et les écritures confirmées dans une base libSQL durable. L’application conserve sa propre copie SQLite chiffrée et sa file d’opérations. Android planifie la reprise sur un réseau disponible avec WorkManager.

Le périmètre actuel couvre le jumelage des comptes de gestion, la lecture des sections, années, périodes et promotions, la modification des sections et la création d’années scolaires. L’import pilote initialise ce catalogue avec ses identifiants historiques. Les dossiers, inscriptions, finances, enseignants, présences, notes et délibérations continuent sur leur circuit historique. Les paiements en attente conservent leur statut provisoire.

## Projet de préproduction

1. Créer un projet de préproduction distinct et définir `scolia-pro/deploy` comme dossier racine, avec Node.js 24 et le préréglage Other. Les règles de `vercel.json` dirigent `/health` et `/v1/…` vers la fonction.
2. Raccorder une base Turso dédiée. Garder `TURSO_DATABASE_URL`, `TURSO_AUTH_TOKEN`, `SCOLIA_AUTH_HMAC_KEY` et `SCOLIA_PAIRING_AUTH_KEY` dans les variables serveur Vercel. Les clés de session et de jumelage sont distinctes et contiennent chacune au moins 32 octets aléatoires encodés en base64url. Les appareils reçoivent seulement une URL HTTPS et leurs invitations.
3. Exécuter `npm ci` puis `npm run migrate` depuis `scolia-pro/deploy`, avec les variables de base injectées dans le processus. Chaque migration est tracée par son empreinte et validée dans une transaction. La fonction répond 503 si les contraintes de référence ou le schéma de l’adaptateur sont indisponibles.
4. Déployer depuis ce projet isolé. Vérifier la réponse de `/health` et le refus 401 d’une lecture du catalogue sans session. Vérifier les redirections, l’accessibilité pour l’application native et le fonctionnement des quotas dans le projet de préproduction.

La fonction utilise les contraintes relationnelles et les déclencheurs du protocole central existant. Une modification confirmée, son accusé et son événement sont enregistrés dans la même transaction. Les tentatives d’identité sont limitées par origine et par invitation ou appareil, avec des compteurs centralisés. Vercel doit fournir l’en-tête de provenance par son proxy de confiance.

## Préparer un établissement fictif

Utiliser une sauvegarde cohérente d’une école fictive et un compte actif de secrétariat qui a déjà pu ouvrir sa session. L’import lit la sauvegarde en lecture seule, conserve les identifiants et importe uniquement le catalogue et le compte de gestion choisi. Les identifiants de connexion sensibles restent côté serveur et dans la copie protégée de l’appareil.

```sh
npm run bootstrap -- /chemin/recette.db recette --dry-run
SCOLIA_IMPORT_AUTORISE=1 npm run bootstrap -- /chemin/recette.db recette --import /chemin/prive/invitation.json
```

La simulation applique les contraintes dans une transaction annulée et affiche les nombres de lignes. L’import complet refuse une école déjà présente et enregistre l’invitation dans un fichier privé à usage unique, valable dix minutes. Remettre ce fichier uniquement au titulaire. Pour une recette locale, définir `TURSO_DATABASE_URL=file:/chemin/central.db` et `SCOLIA_VERIFICATION_LOCALE=1`.

## Relier le téléphone

Sur le serveur de recette, configurer `Scolia__Central__Origin` avec l’origine HTTPS du projet Vercel. Le client vérifie cette origine sur la session scolaire authentifiée. Dans **Configuration → Sections → Relier le serveur central**, saisir l’adresse communiquée par l’établissement, l’identifiant de l’invitation, son code et le mot de passe du compte ouvert.

Une fois la liaison confirmée, le client prépare la copie locale. L’écran **Sections centrales** permet ensuite de lire et de modifier cette copie pendant une coupure. Le statut « en attente » reste affiché jusqu’à validation centrale. Une modification concurrente est conservée comme conflit pour décision de l’utilisateur. Au retour d’Internet, la reprise utilise la file SQLite et les identifiants d’opération existants.

Une mise en service réelle demande la validation du déploiement, un import autorisé, une sauvegarde testée, la gestion des révocations centrales et une recette Android avec extinction du téléphone serveur. L’intervalle d’exécution en arrière-plan dépend du système Android.

## Recette reproductible

```sh
npm ci
npm test
npm --prefix cloudflare-central test
```

Les essais utilisent une base libSQL locale et des comptes fictifs. Ils couvrent le jumelage de deux appareils, le catalogue partagé, la perte d’accusé, une réouverture de la base, l’idempotence, les conflits, l’isolation entre écoles, la révocation, la limitation des demandes et l’import atomique d’une sauvegarde.
