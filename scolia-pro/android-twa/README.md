# SCOLIA Pro Android — TWA

Application distincte des éditions SCOLIA Phone, Console et du raccourci PWA. Origine unique : https://scolia.jp-services.org. Package de distribution : org.jpservices.scolia.web. Android 7+ ; cible API 36. Android Browser Helper 2.8.0 ; Gradle 8.13 / JDK 17.

## Compiler

Installer SDK Android 36, Build Tools 36.0.0 et Gradle 8.13. Exécuter `gradle :app:assembleDebug :app:assembleRelease :app:lintRelease` depuis ce dossier. La CI réalise ces contrôles. L'APK debug (package .validation) n'est pas associé au domaine et ne doit pas être distribué comme version finale. L'APK release initial est non signé.

## Signature et association

Créer et sauvegarder une clé de distribution dédiée, hors Git, dans un coffre de confiance. Ne pas réutiliser une clé de SCOLIA natif sans décision explicite. Configurer les secrets GitHub SCOLIA_TWA_KEYSTORE_B64, SCOLIA_TWA_STORE_PASSWORD, SCOLIA_TWA_KEY_ALIAS et SCOLIA_TWA_KEY_PASSWORD. La signature est réservée au déclenchement manuel sur la branche autorisée (le workflow doit être disponible sur la branche par défaut pour le déclenchement GitHub). Incrémenter versionCode avant chaque nouvelle distribution native.

La compilation signée produit l'APK, son SHA256 et l'empreinte réelle du certificat (apksigner). Définir SCOLIA_TWA_CERT_SHA256 dans Vercel sur l'environnement servant le domaine, avec cette empreinte publique, puis redéployer. En cas de Play App Signing, ajouter l'empreinte du certificat de signature Play, pas la clé d'upload. Le point /.well-known/assetlinks.json doit répondre 200 JSON sans redirection ni authentification ; sans certificat configuré, il renvoie [] (aucune association autorisée).

## Validation avant distribution

Vérifier la réponse du domaine depuis un navigateur non authentifié et l'association Digital Asset Links du package avec l'empreinte signée. Tester sur Android 16 réel : installer l'APK, ouvrir depuis le lanceur, constater l'absence de barre d'adresse et de raccourci Chrome « Paramètres des sites » (menu exact dépend de l'OS), vérifier heure/batterie, connexion, reprise, PDF et téléchargement. Le navigateur compatible reste nécessaire et garde la gestion des permissions Web. Une association non validée peut ouvrir une Custom Tab avec barre d'adresse : ne pas masquer cet échec ni contourner la vérification. Ne pas importer de données réelles dans la prévisualisation. Pas de publication Google Play automatique. La PWA et les versions natives restent inchangées.

Référence : https://developer.chrome.com/docs/android/trusted-web-activity/integration-guide
