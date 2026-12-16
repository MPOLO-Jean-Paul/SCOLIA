# SCOLIA Pro Android — TWA

Application distincte des éditions SCOLIA Phone, Console et du raccourci PWA. Origine unique : https://scolia.jp-services.org. Package de distribution : org.jpservices.scolia.web. Android 7+ ; cible API 36. Android Browser Helper 2.8.0 ; Gradle 8.13 / JDK 17.

## Compiler

Installer SDK Android 36, Build Tools 36.0.0 et Gradle 8.13. Exécuter `gradle :app:assembleDebug :app:assembleRelease :app:lintRelease` depuis ce dossier. La CI réalise ces contrôles. L'APK debug (package .validation) n'est pas associé au domaine et ne doit pas être distribué comme version finale. L'APK release initial est non signé.

## Signature et association

La clé peut être créée une fois par le workflow SCOLIA TWA - initialiser la clé de signature. Le propriétaire crée un jeton GitHub fine-grained, limité au dépôt SCOLIA avec Repository permissions → Secrets: Read and write (durée courte), puis l'enregistre comme secret Actions SCOLIA_TWA_BOOTSTRAP_TOKEN. Ne jamais l'envoyer dans une conversation, un commit ou un journal. Relancer le job bootstrap sur la branche prévue. Le workflow génère une clé RSA 3072 bits PKCS12 valide 30 ans et enregistre la clé et son mot de passe ensemble dans le secret chiffré SCOLIA_TWA_SIGNING_BUNDLE. Il refuse de remplacer une clé existante. Seule l'empreinte publique est publiée dans le résumé. Révoquer le jeton et supprimer le secret temporaire après succès. Ne jamais stocker la clé dans Git ni dans un artifact public. Le secret GitHub n'est pas un coffre de sauvegarde récupérable : prévoir une sauvegarde chiffrée hors ligne sous contrôle du propriétaire avant distribution durable. Ne pas réutiliser une clé native. Les nouveaux runs push de la branche autorisée ou les déclenchements manuels signent avec ce secret, jamais les PR. Relancer la compilation après création du secret (les secrets sont lus au début du run). Incrémenter versionCode avant chaque nouvelle distribution native.

La compilation signée produit l'APK, son SHA256 et l'empreinte réelle du certificat (apksigner). Définir SCOLIA_TWA_CERT_SHA256 dans Vercel sur l'environnement servant le domaine, avec cette empreinte publique, puis redéployer. En cas de Play App Signing, ajouter l'empreinte du certificat de signature Play, pas la clé d'upload. Le point /.well-known/assetlinks.json doit répondre 200 JSON sans redirection ni authentification ; sans certificat configuré, il renvoie [] (aucune association autorisée).

## Validation avant distribution

Vérifier la réponse du domaine depuis un navigateur non authentifié et l'association Digital Asset Links du package avec l'empreinte signée. Tester sur Android 16 réel : installer l'APK, ouvrir depuis le lanceur, constater l'absence de barre d'adresse et de raccourci Chrome « Paramètres des sites » (menu exact dépend de l'OS), vérifier heure/batterie, connexion, reprise, PDF et téléchargement. Le navigateur compatible reste nécessaire et garde la gestion des permissions Web. Une association non validée peut ouvrir une Custom Tab avec barre d'adresse : ne pas masquer cet échec ni contourner la vérification. Ne pas importer de données réelles dans la prévisualisation. Pas de publication Google Play automatique. La PWA et les versions natives restent inchangées.

Référence : https://developer.chrome.com/docs/android/trusted-web-activity/integration-guide
