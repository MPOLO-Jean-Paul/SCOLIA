# Domaines officiels de SCOLIA — console 1.2.3 et relais 0.1.1

| Usage | Adresse |
| --- | --- |
| Console web propriétaire | https://console.jp-services.org/console |
| API de la console native | https://console.jp-services.org/api/v1/owner/ |
| Notice publique des écoles | https://scolia-pro-owner.jp-services.org/api/v1/notice |
| API des serveurs scolaires | https://scolia-pro-owner.jp-services.org/ |
| Relais chiffré | wss://relay.jp-services.org/ |

Le même Worker propriétaire sert les deux premiers domaines. Les bases D1 et le bucket R2 existants sont réutilisés. Le déploiement crée les deux domaines personnalisés et leur routage Cloudflare. L'ancien hostname `workers.dev` reste actif pour les serveurs déjà configurés ; toutes les nouvelles adresses affichées par la console sont celles du domaine JP-Services.

La console et `/api/v1/owner/*` exigent Cloudflare Access puis le jeton propriétaire. L'API publique des écoles et le relais ne doivent pas être soumis à une connexion propriétaire interactive. La notice doit répondre en JSON, et WSS doit accepter le protocole SCOLIA avec les capacités de salle propres aux appareils. Le test ne retire aucune protection des routes propriétaires.

Avant modification, le relais officiel a répondu correctement et a transmis une requête et sa réponse chiffrées dans une salle de test éphémère. Le domaine public `scolia-pro-owner.jp-services.org` ne se résolvait pas encore en DNS ; l'entrée Access affichée dans une capture ne crée pas à elle seule le domaine ni le routage du Worker.

Les contrôleurs de production sur `main` pointent vers une révision immuable testée. Le Worker propriétaire et le relais sont déployés séparément des installateurs. La console native conserve ses certificats Android Admin et Windows indépendants, ses contrôles de signature, son coffre chiffré et son canal `scolia-owner-v*`.

Après déploiement, `scripts/check-domains.mjs` vérifie les adresses publiques et le refus de l'accès propriétaire anonyme. `dotnet run --project smoke/RelaySmoke.csproj -c Release -- wss://relay.jp-services.org/ 0.1.1`, depuis le projet relais, vérifie le certificat TLS, la version, les deux connexions et un aller-retour AES-256-GCM sans donnée d'école. Les clés de test ne sont jamais imprimées.

## Résultat du déploiement du 29 novembre 2026

Le [relais 0.1.1](https://github.com/MPOLO-Jean-Paul/SCOLIA/releases/tag/scolia-relay-v0.1.1)
est publié et déployé : santé HTTP 200, certificat TLS vérifié, deux connexions WSS 101 et
aller-retour AES-256-GCM validé sur `relay.jp-services.org`. Le paquet publié et son empreinte
SHA-256 ont également été téléchargés et vérifiés.

Le Worker propriétaire 1.2.3 sert les deux domaines officiels avec les bases D1, le bucket R2
et les secrets existants. La notice publique répond en HTTP 200 avec `service_version: 1.2.3`.
La console et l'API propriétaire redirigent les visiteurs anonymes vers Cloudflare Access.
La connexion propriétaire avec des identifiants réels n'a pas été testée depuis cette session.

La validation complète du nouveau domaine scolaire reste bloquée : Cloudflare refuse les autres
chemins publics avec HTTP 403, erreur 1050 (`Default-Deny`). Le déploiement n'est pas déclaré
entièrement validé tant que ces chemins n'atteignent pas le Worker.

### Terminer le routage public Cloudflare

Le workflow `SCOLIA domaines - routes publiques scolaires` sur `main` prépare une application Access
distincte limitée à ces destinations :

| Hôte | Chemin |
| --- | --- |
| `scolia-pro-owner.jp-services.org` | `/health` |
| `scolia-pro-owner.jp-services.org` | `/api/v1/register` |
| `scolia-pro-owner.jp-services.org` | `/api/v1/heartbeat` |
| `scolia-pro-owner.jp-services.org` | `/api/v1/server/*` |
| `scolia-pro-owner.jp-services.org` | `/api/v1/device/*` |

L'action Access de cette seule application est **Bypass**, règle **Everyone** : l'authentification
des API scolaires demeure assurée par SCOLIA. La notice a déjà son accès fonctionnel. Ne pas inclure
`/console`, `/api/v1/owner/*` ni le domaine `console.jp-services.org` dans cette exception.

Le plan sans modification a réussi. L'application effective a été refusée par Cloudflare au
`POST /access/apps` (HTTP 403, code 1010), sans application créée ni règle existante modifiée.
Le jeton `CLOUDFLARE_API_TOKEN` de l'environnement GitHub `scolia-owner-production` doit disposer du droit
**Account → Access: Apps and Policies → Edit** sur le compte concerné. Ajouter cette permission au jeton
existant conserve les droits de déploiement ; si un nouveau jeton le remplace, conserver aussi les droits
Workers, domaines personnalisés, D1 et R2 déjà utilisés. Aucun secret ne doit être envoyé dans la conversation.

Après configuration de ce droit :

1. Relancer `scolia-domaines-public-routes.yml` sur `main` avec `apply=true`.
2. Vérifier la santé 200/version 1.2.3, la notice publique 200 et les réponses JSON du Worker pour les API
   scolaires. Sans jeton, les routes serveur/appareil doivent refuser l'accès ; un refus JSON SCOLIA est attendu.
3. Vérifier que les deux chemins propriétaires restent protégés par Access.
4. Relancer le job de déploiement propriétaire en échec dans
   [l'exécution 46228640385](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/46228640385).

Le workflow retire uniquement l'application qu'il vient de créer si sa vérification échoue. Les politiques
propriétaires et les applications préexistantes restent conservées. La même exception peut être configurée
dans le tableau de bord Cloudflare si la modification du jeton n'est pas souhaitée.

### Installateurs de la console

Les tests du Worker (53), les tests natifs (38), les compilations Windows et Android ainsi que le lancement
Android sur émulateur ont réussi pour la source 1.2.3. Le canal officiel reste bloqué par huit paramètres de
signature absents, confirmés par le contrôle préalable de
[l'exécution 46228645153](https://github.com/MPOLO-Jean-Paul/SCOLIA/actions/runs/46228645153).
La [procédure de signature](CONSOLE_SIGNATURES_PRODUCTION.md) décrit les six secrets et les deux variables
publiques à configurer dans GitHub Actions. Les protections de signature restent actives.

Une préversion utilise le paquet Android distinct `com.jpservices.scolia.owner.preview`, signé par un
certificat de test, et un installateur Windows sans Authenticode tant que le certificat est absent.
Elle ne constitue pas une mise à jour officielle du paquet administrateur. Le canal des écoles 1.3.18
et ses clés demeurent indépendants de ces publications.
