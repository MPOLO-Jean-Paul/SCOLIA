# Mises à jour Windows par le Microsoft Store

Produit existant : **9P5JGM45F8MT** (identité `JP-Services.SCOLIAPro`). On le met à jour ; on n'en crée pas un autre.

## État réel
- Rien n'a été soumis ni publié. L'API Partner Center n'a jamais été appelée avec succès.
- Fiche publique relue : « SCOLIA Pro », éditeur JP-Services, gratuit, x64, famille `JP-Services.SCOLIAPro_3gcfhq8y6dayy`
  (paquet Store de type MSIX), dernière mise à jour le 2026-12-15.
- **Le numéro de version publié n’apparaît ni sur la fiche ni dans le catalogue public** (téléchargement d’environ 85 Mo) :
  à lire dans Partner Center.
- La chaîne vient de `prepare/store-automation-20261224` ; elle n'est pas sur `main`, donc elle ne peut pas encore tourner.
- Tests de garde hors ligne : réussis. Construction MSIX : réussie en CI jusqu'à la 1.3.45 (candidat client), pas pour la 1.3.53.

## Ce qui bloque la 1.3.53
1. Ses sources ne contiennent pas le mode Store (`ScoliaStoreBuild`, données dans LocalState, mises à jour par le Store) :
   à reporter depuis `prepare/windows-store-1.3.45-package-only`, puis à retester.
2. Le sélecteur n'accepte qu'une release officielle `scolia-pro-v<version>` de **ce** dépôt, avec le marqueur
   `scolia-pro/docs/WINDOWS_STORE_APPROVED_<version>.json` créé après recette Windows.
3. Le locataire Entra répondait `AADSTS5000228` au dernier diagnostic ; non résolu.

Le paquet est le **client connecté**, pas le serveur Windows.

## Actions du propriétaire (une fois)
1. Partner Center › le produit : noter la version publiée, le format du paquet, l'identité et l'éditeur.
2. Se connecter soi-même à Entra (double facteur compris). Vérifier si une application existe déjà pour SCOLIA et la
   réutiliser ; sinon en créer une dédiée, l'associer à Partner Center avec le rôle demandé par la documentation
   Microsoft, limité à ce qui est possible.
3. GitHub › Settings › Environments : créer `microsoft-store-production`, **avec vous comme approbateur obligatoire**,
   branche autorisée `main`.
4. Y enregistrer `AZURE_AD_TENANT_ID`, `AZURE_AD_APPLICATION_CLIENT_ID`, `AZURE_AD_APPLICATION_SECRET`.
   Ne jamais les coller dans une conversation ni dans un fichier.
5. Variables du dépôt : `STORE_PRODUCT_ID=9P5JGM45F8MT`, `SCOLIA_STORE_MIN_VERSION` (première version approuvée),
   `SCOLIA_STORE_AUTO_SUBMIT=false` jusqu'à la recette autorisée.

## Déroulement d'une mise à jour
| Étape | Job | Effet sur le Store |
|---|---|---|
| Choisir la release officielle et vérifier sa provenance | `release` | aucun |
| Lire identité et version publiée (approbation) | `preflight` | lecture seule |
| Compiler, tester installation et mise à niveau, empaqueter | `msix` | aucun |
| Soumettre à la certification (approbation) | `submit` | crée et envoie la soumission |
| Publication | Microsoft | après certification |

Lancement : Actions › « SCOLIA Pro — Microsoft Store officiel » › Run workflow, depuis `main`. Microsoft signe le MSIX.
Un brouillon existant dans Partner Center n'est jamais modifié ni supprimé : la chaîne s'arrête.

La certification locale (Windows App Certification Kit) n'est pas automatisée : la passer à la main sur le paquet
avant d'approuver `submit`.

Détails techniques : `scolia-pro/docs/WINDOWS_STORE_AUTOMATION.md`.
Documentation Microsoft : https://learn.microsoft.com/en-us/windows/apps/publish/msstore-dev-cli/github-actions
