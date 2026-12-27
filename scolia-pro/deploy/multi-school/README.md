# SCOLIA Natif — coordinateur Linux multi-écoles (lot 1, recette isolée)

**Base officielle : 1.3.50, commit 62707a1255833fc6808a68274149eac9d7c35ab5.** Aucun déploiement, aucun service public, aucun établissement réel, aucune synchronisation de données métier n'est effectué ici.

## État d'origine vérifié

| Composant | Réellement disponible | Limite |
|---|---|---|
| SCOLIA Natif ASP.NET/SQLite | Base locale par école et serveur métier, rôles, données, notes, reçus, validation, cache et outbox | Un seul établissement par base et par `Scolia.DedicatedHost`; contrôle de GUID avant démarrage |
| Console propriétaire | Enregistrement automatique des nouvelles écoles depuis 1.3.21, identifiants/état de licence, serveurs/versions, métadonnées et état de sauvegarde | Ne reçoit pas le contenu des dossiers, ne devient pas le serveur académique |
| Relais WSS | Transport chiffré de bout en bout pour joindre le serveur de l'école | Ne constitue ni base centrale, ni serveur de secours autonome |
| Continuité cloud R2/D1 | Copie chiffrée, boîte de relève chiffrée, idempotence et accusés du serveur métier | Un téléphone déconnecté ne peut pas être remplacé par un second écrivain sur D1; D1 ne conserve que manifestes chiffrés |
| Cloudflare Central/Vercel–Turso | Fondations multi-tenant testées, jumelage et catalogue sections/années/promotions, métadonnées et ACK | Prototype de synchronisation limité, pas d'autorité pour dossiers, paiements, notes, présence et ensemble du métier |
| SCOLIA Web PostgreSQL | Comptes/sessions par école, registre, pointage, certaines importations | N'est pas la réplication intégrale du serveur natif; ne pas fusionner aveuglément les identités, reçus ou cotes |

Sources locales : `../dedicated-host/README.md`, `../owner-console/README.md`, `../cloudflare/README.md`, `../cloudflare-central/README.md`, `../vercel-central/README.md`, `../../docs/FINALISATION_SCOLIA_PRO.md`.

## Lot 1 — ce que le code fait effectivement

`Scolia.MultiSchoolCoordinator` est un **plan de contrôle local Linux**, sans écoute HTTP, sans API réseau, sans données nominatives d'élèves ou d'utilisateurs. Le CLI exige le compte root obtenu via l'authentification de l'OS (sudo), et refuse les invites/secrets dans les arguments, redirections ou logs. Cette frontière OS n'est pas une authentification distante : elle sera complétée dans le lot d'enrôlement du téléphone.

- Annuaire atomique et durable `/var/lib/scolia-coordinator`, mode 0700 et registre/verrou 0600, propriétaire Unix vérifié (UID effectif; aucun lien suivi). Verrou exclusif lors de chaque changement, écriture temporaire puis renommage, aucune adoption silencieuse de dossiers orphelins.
- Écoles indexées par GUID stable, port loopback réservé distinct (5100–5999), compte Unix dédié à prévoir, état et fuseau IANA.
- Un dossier privé par école sous `/var/lib/scolia-tenants/<GUID sans tiret>/data`, mode 0700. Aucun compte Unix, SQLite ou secret de production créé ici. Le dossier reste sous contrôle root jusqu'au provisionnement vérifié du compte Unix propre à l'école. Ce provisionnement devra rendre les parents traversables sans les rendre listables et vérifier propriétaire/permissions.
- Enrôlement administratif **local** explicite : préparer, générer une invitation de 256 bits valable dix minutes, accepter dans un terminal local. Seul SHA-256 de l'invitation est persisté; rotation, expiration, liaison au GUID et consommation atomique. Cela n'inscrit pas encore un appareil téléphonique ou un utilisateur métier.
- Écoles existantes : `ExternalPhone`, le téléphone reste seul écrivain. Écoles nouvelles : `Unassigned`, aucun écrivain. **Tous les démarrages centraux sont bloqués dans ce lot**, même après acceptation. L'état `health` ne montre que des compteurs, pas de GUID/chemin/jeton ni identité d'école.
- `plan` produit le plan typé et exact d'isolement (GUID, compte, port, dossier, fichier de liaison privé, unité distincte), qui sera utilisé par le lanceur protégé dans le lot suivant. Aucun fichier systemd et aucun processus métier actif n'est provisionné maintenant. Ne pas lancer l'ancienne commande `SCOLIA-Dedie servir` à partir de ces plans.

## Tests de synthèse

```sh
cd scolia-pro
dotnet test tests/Scolia.MultiSchoolCoordinator.Tests/Scolia.MultiSchoolCoordinator.Tests.csproj -c Release
```

Deux GUID fictifs, racines temporaires, invitation d'une autre école refusée, réutilisation et expiration, redémarrage, réservation unique, séparation des dossiers/ports/comptes, permissions et liens symboliques, état sans secrets, refus d'une deuxième autorité. Le workflow Linux construit un paquet de recette sans installer le service ou le publier.

## Trajectoire suivante — validation obligatoire avant chaque ouverture

1. **Bootstrap central des nouvelles écoles.** Vue propriétaire locale, authentification propre au PC, confirmation de création (pas de données de démonstration), GUID émis une seule fois, enregistrement de licence séparé et audité via le contrat existant seulement après validation des paramètres. Instance métier séparée pour chaque école : compte Unix sans shell et UID unique, même binaire officiel ASP.NET immuable, base SQLite et clés de protection isolées sur volume Linux persistant, unité systemd indépendante limitée à sa propre racine, boucle locale et port réservé. Vérifier que deux instances synthétiques réelles démarrent avec leurs propres bases, droits et ports; aucune référence croisée.
2. **Découverte et enrôlement des téléphones.** L'annuaire propriétaire connaît déjà les nouvelles écoles par le registre commercial, mais l'instance du PC ne reçoit pas automatiquement leur base. Contrat d'enrôlement explicite par GUID et identité vérifiée du serveur, défi signé clé d'appareil et preuve de compte/autorité, consentement école, invitation à usage unique, révocation, pas de scan sauvage de réseau ni lecture de clés. Liaison au relais existant approuvée par l'école; serveur central du PC reste local, aucune ouverture DB/HTTP Internet. Une modification de l'application native et de son parcours Configuration est requise.
3. **Réplication et fonctionnement hors ligne.** Réutiliser `OfflineDatabase`, `OfflineStore` et le protocole natif : cache SQLite chiffré par école/appareil/compte, outbox avec clé stable par opération, confirmation serveur explicite, reprise et dédoublonnage. Synchroniser les écritures métier via leurs validateurs historiques, jamais par copy SQLite concurrente. Snapshot/version et révision par école, journal de changements typés, réconciliation et conflits explicites; ACK après transaction locale. Reçu final émis une seule fois par l'autorité, écritures offline provisoires. Aucun basculement de notes, paiements ou inscriptions tant que tests par module, annulations, doublons, conflits et confidentialité non réalisés.
4. **Anciennes écoles sans perte.** Pendant découverte/vérification, le téléphone reste seul écrivain; seules métadonnées ou copies chiffrées volontairement exportées peuvent être mises en miroir en lecture seule, si autorisées. Le PC ne lit pas les contenus sans la clé de l'établissement. Le futur mécanisme de reprise contrôlée devra vérifier archive, école, intégrité, versions, files en attente, réconciliation et sauvegarde/restauration avant une remise d'autorité irréversible. Une génération d'autorité par école, verrou de provisionnement et règle de clôture empêchent deux serveurs finaux; aucun multi-maître pour données financières. La remise d'autorité n'est pas implémentée par ce lot.
5. **Disponibilité et secours.** Service/boot Windows séparé après test WSL2, surveiller stockage et RAM, sauvegardes chiffrées par école sur un autre support (clé conservée hors PC), restauration testée, audit local et supervision de cœurs/ports sans données scolaires. Systemd seul ne maintient pas WSL actif; tâche Windows de maintien sous le compte propriétaire, tests redémarrage et veille, onduleur si possible. Un PC éteint ne répond pas : les autres appareils travaillent hors ligne et n'affichent jamais de reçu définitif avant confirmation.

## Invariants non négociables

- Une école = une base et une autorité métier; aucun mélange de tables, secrets, caches, journaux ou comptes. L'identité de l'école est déduite de la session/liaison vérifiée et non du GUID fourni librement par un client.
- Aucun nouveau site, DNS, Worker, compte externe, DB cloud, ni modification de licences sans validation.
- Ce lot reste une recette; il ne modifie pas le paquet mono-école 1.3.49 installé sur le PC.
