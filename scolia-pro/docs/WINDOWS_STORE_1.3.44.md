# SCOLIA Pro Client — candidat Microsoft Store 1.3.44.0

Ce candidat reprend le mécanisme MSIX précédemment testé sur 1.3.26.0, mais depuis la base officielle 1.3.44. Il s'agit du **client connecté**, pas du serveur principal Windows. Il n'installe pas de service et ne requiert pas de privilèges d'administration. Le package garde ses données de connexion dans LocalState, utilise le Store pour les mises à jour et ne lance pas de téléchargement/installation EXE depuis sa fenêtre de mise à jour.

Le workflow produit deux versions de validation, avec une identité et un certificat éphémères distincts du Store, puis vérifie installation, lancement, connexion au serveur de démonstration et mise à niveau conservant la connexion. Ensuite seulement il construit le package destinataire Partner Center, vérifie son identité et génère le SHA-256. Aucun déploiement automatique, aucun secret, aucune signature de production.

## Soumission manuelle (après validation et accord)

1. Ouvrir https://partner.microsoft.com/fr-fr/dashboard/products/9P5JGM45F8MT/overview avec le compte développeur. Vérifier l'identité du produit, son état, son dernier numéro de package et les valeurs de nom et d'éditeur du manifeste. Toute différence implique un arrêt, pas la création d'un autre produit par défaut.
2. Récupérer uniquement l'artefact SCOLIA_Pro_Client_MSIX_Partner_Center_x64 de la recette réussie et contrôler son SHA-256. Le package de validation n'est jamais destiné à une école.
3. Ajouter le MSIX 1.3.44.0 dans la soumission du produit existant, contrôler les pages, version et architecture, effectuer WACK sur Windows si possible. Avant certification, vérifier la conservation des données d'un client Store précédemment installé. La recette synthétique ne prouve pas la migration des installations EXE existantes : sauvegarder leurs données et ne pas désinstaller le serveur.
4. Microsoft signe les packages MSIX après certification. Ne pas confondre avec un EXE/MSI direct, qui exige une signature Authenticode de confiance.

L'automatisation Microsoft Store nécessite un locataire Entra opérationnel lié à Partner Center, un Client ID et un client secret sauvegardé uniquement comme secret GitHub, avec droits de soumission limités. Les données précédemment fournies (identifiant produit et locataire) ne sont pas des credentials. Ne pas entrer de carte bancaire, ne pas contourner les refus d'accès et ne pas publier sans accord.

Sources officielles : https://learn.microsoft.com/en-us/windows/apps/publish/get-started ; https://learn.microsoft.com/en-us/windows/apps/publish/msstore-dev-cli/github-actions ; https://learn.microsoft.com/en-us/windows/apps/publish/store-readiness-checklist .
