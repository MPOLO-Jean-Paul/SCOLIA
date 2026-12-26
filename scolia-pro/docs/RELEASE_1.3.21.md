# SCOLIA Pro 1.3.21 — Connectivité et clics Android

- Le menu **Connectivité** regroupe deux destinations : **Réseau**, pour les réglages réseau existants, et **Accès à la console**, qui ouvre l’administration JP-Services sur son domaine officiel. Ce lien est proposé sur téléphone et ordinateur.
- Android : un clic confirmé produit un retour visuel bref et une ouverture en fondu. Le passage du doigt, le premier contact et le défilement gardent les cartes, les textes et les icônes stables.
- Après la configuration d’une école, son identifiant local, son code officiel et ses coordonnées d’établissement rejoignent automatiquement le registre administrateur dès qu’Internet est disponible. Les versions des serveurs et des clients sont rattachées à leur école. La file locale chiffrée reprend les envois après une coupure sans créer de doublons.
- La console web présente les nouvelles écoles et leurs appareils. L’administrateur peut activer les alertes système dans son navigateur, y compris lorsque la console est fermée. Les comptes internes, mots de passe et dossiers scolaires ne sont pas transmis au registre.

L’accès à la console reste protégé par Cloudflare Access et le jeton administrateur. L’inscription automatique exige le nouveau service propriétaire 1.2.4 et des routes scolaires publiques correctement configurées ; un blocage de ce service conserve l’inscription en attente sans empêcher le travail scolaire.

L’APK conserve la signature de distribution et un numéro de version supérieur à 1.3.20 pour permettre la mise à jour des installations existantes.
