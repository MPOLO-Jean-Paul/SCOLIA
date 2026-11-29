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
