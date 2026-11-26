# ProductCatalog.Api — TP1 à TP3 DevOps

Microservice **ASP.NET Core 10 (Minimal API)** + **SQL Server 2022**, conteneurisé, versionné avec Git, puis validé par un pipeline **CI/CD GitHub Actions** (tests xUnit, rapports TRX, publication Docker Hub).

## 1. Arborescence

```text
product-catalog/
├── .dockerignore
├── .env                       # secrets locaux (NON versionné)
├── .env.example               # modèle versionné des variables requises
├── .github/workflows/ci-cd.yml # pipeline CI/CD (3 jobs)
├── .gitignore
├── Dockerfile                 # build multi-stage (SDK -> publish -> aspnet runtime)
├── README.md                  # ce rapport
├── compose.yaml               # orchestration api + db + volume + réseau
├── src/
│   └── ProductCatalog.Api/
│       ├── Data/AppDbContext.cs
│       ├── Models/Product.cs
│       ├── Program.cs
│       ├── appsettings.json
│       └── ProductCatalog.Api.csproj
└── tests/
    └── ProductCatalog.Tests/
        ├── ProductUnitTests.cs         # 2 tests en mémoire (InMemory)
        ├── ProductIntegrationTests.cs  # 1 test avec vrai SQL Server
        └── ProductCatalog.Tests.csproj
```

## 2. Démarrage rapide (Compose)

> **État nettoyé** : les anciens conteneurs manuels `catalog-api` / `catalog-db` et le réseau `catalog-net` non géré par Compose ont été supprimés. Compose recrée maintenant son propre réseau étiqueté `com.docker.compose.network=backend-net`. Si vous en recréez manuellement, utilisez `docker rm -f catalog-api catalog-db` et `docker network rm catalog-net` avant `docker compose up`.

```powershell
# 1. Copier le modèle d'environnement et personnaliser le mot de passe
Copy-Item .env.example .env

# 2. Construire et démarrer la pile
docker compose up -d --build

# 3. Observer la montée en charge (db doit passer à (healthy) avant l'API)
docker compose ps

# 4. Logs de l'API
docker compose logs -f api

# 5. Test du healthcheck
curl -i http://localhost:5000/health
```

Swagger : <http://localhost:5000/swagger> — le port est configurable via `API_PORT` dans `.env` (votre `.env` local utilise **5000** ; `.env.example` contient **5010** depuis la résolution du conflit TP2).

Arrêt : `docker compose down` (ajouter `-v` pour supprimer aussi le volume `mssql-catalog-data`).

## 3. Commandes Docker manuelles utilisées avant Compose

```powershell
docker build -t productcatalog-api:1.0 .
docker network create catalog-net

docker run -d --name catalog-db --network catalog-net `
  -e "ACCEPT_EULA=Y" -e "MSSQL_SA_PASSWORD=DevOpsPass2026!#" `
  -e "MSSQL_PID=Developer" -m 2g `
  mcr.microsoft.com/mssql/server:2022-latest

docker run -d --name catalog-api --network catalog-net -p 5000:8080 `
  -e 'ConnectionStrings__CatalogDbConnection=Server=catalog-db,1433;Database=CatalogDb;User Id=sa;Password=DevOpsPass2026!#;TrustServerCertificate=True;' `
  productcatalog-api:1.0

# Persistance : volume managé monte sur /var/opt/mssql
docker volume create mssqldata-catalog
```

Sans volume, les données sont perdues à la destruction du conteneur (writable layer). Avec le volume, elles survivent au redémarrage/remplacement du conteneur SQL Server.

## 4. Endpoints

| Méthode | Route        | Description |
|--------|--------------|-------------|
| GET    | `/health`    | Healthcheck applicatif (Measurement — CALMS) |
| GET    | `/api/get-all-products` | Liste des produits |
| POST   | `/api/create-product` | Création d'un produit (`Id` généré par SQL Server) |
| GET    | `/api/get-product/{id}` | Récupération d'un produit par son identifiant (404 si absent) |
| DELETE | `/api/products/{id}` | Suppression d'un produit (404 si absent, 204 si supprimé) |

`Product` : `Id` (int, identity), `Name` (requis, max 30), `Price` (decimal 10,2). La table est créée automatiquement au démarrage via `EnsureCreated()`.

---

# 5. Compte rendu

## 5.1 Mesure et observation (Measurement)

Commande exécutée sur la pile de vérification :

```powershell
docker stats --no-stream --format 'table {{.Name}}\t{{.CPUPerc}}\t{{.MemUsage}}\t{{.MemPerc}}\t{{.NetIO}}\t{{.PIDs}}'
```

Relevé observé (après création d'un produit) :

| Conteneur | CPU | Mémoire | % mémoire | Réseau (E/S) | PIDs |
|-----------|-----|---------|-----------|--------------|------|
| `catalog-api` | 0,11 % | 61,7 MiB / 15,53 GiB | 0,39 % | 13,2 kB / 10,5 kB | 36 |
| `catalog-db`  | 1,41 % | 1,089 GiB / 2 GiB | 54,47 % | 10 kB / 9,97 kB | 246 |

**Comparaison.** L'API est très légère (quelques dizaines de MiB, peu de processus) : elle ne fait que relayer les requêtes HTTP et EF Core. SQL Server consomme beaucoup plus (≈ 1,1 GiB, limite imposée à 2 GiB, 246 threads/processus) car il maintient les buffers, le journal des transactions et ses propres threads. C'est pourquoi `-m 2g` est indispensable : sans limite, SQL Server réserverait une grande partie de la RAM de l'hôte.

**Pourquoi mesurer ?** Sans mesure, une dérive (fuite mémoire, explosion du nombre de connexions, CPU saturé) n'est détectée qu'après l'incident. La mesure rend le comportement *visible*, permet de fixer des limites réalistes (`mem_limit`, `healthcheck`), de détecter les régressions entre deux versions et de dimensionner l'infrastructure sur des faits plutôt que sur des intuitions. C'est le pilier **Measurement** de CALMS.

**Trois métriques à suivre dans une vraie chaîne DevOps :**
1. **Latence et taux d'erreur HTTP** (p95/p99, 5xx) sur `/api/products` — qualité de service perçue.
2. **Consommation mémoire / CPU par conteneur** (`docker stats`, cAdvisor, Prometheus) — détection des fuites et respect des limites.
3. **Durée et taux de réussite du pipeline CI/CD** (build, tests, déploiement, lead time) — efficacité de la boucle de livraison.

**Ping de port vs healthcheck applicatif.** Un `TCP ping` (ex. `Test-NetConnection ... -Port 1433`) prouve seulement qu'un socket écoute : le processus peut être vivant mais la base inaccessible, verrouillée, en cours de restore, ou avec un environnement invalide. Le healthcheck applicatif exécute ici `sqlcmd -Q "SELECT 1"` : il valide une **requête réelle**, les identifiants `sa`, la base et la disponibilité transactionnelle. Compose ne démarre l'API qu'après `condition: service_healthy`, ce qui évite le piège classique `depends_on` (démarrage = conteneur créé, pas service prêt) et les `EnsureCreated()` qui échouent au boot. De même, `/health` côté API mesure l'état de l'application, pas seulement l'état du port Kestrel.

## 5.2 Automatisation et Lean

Le `Dockerfile` multi-stage sépare le build en plusieurs étapes : `base` (runtime `aspnet`), `build` et `publish` (SDK), puis `final` (runtime + dll publiées). L'image finale ne contient **ni SDK, ni compilateur, ni sources, ni packages NuGet de build, ni `bin/obj`** (grâce au `.dockerignore`) : uniquement les dll publiées et le runtime.

Conséquences directes :
- **Aucune dépendance locale** : le développeur et l'agent CI n'ont besoin que de Docker ; la version du SDK est épinglée par l'image (`10.0`), donc `dotnet build` est reproductible.
- **Lean** : l'image finale passe de ~800–900 Mo (SDK) à **455 Mo** mesurés ; moins d'octets à stocker, à pull et à distribuer.
- **CI/CD** : la couche `restore` est mise en cache (`COPY` du `.csproj` seul avant `dotnet restore`), donc les builds suivants ne re-téléchargent les packages que si le projet change. Surface d'attaque réduite et cycles de pipeline plus courts.

## 5.3 Sécurité

`USER app` dans le stage final exécute Kestrel avec l'utilisateur non-root fourni par l'image `aspnet` (UID 1654), au lieu de `root`.

Risque limité : si une faille (RCE, path traversal, upload) permet à un attaquant d'exécuter du code dans le conteneur, celui-ci n'a **pas les privilèges root**. Il ne peut pas modifier les fichiers système de l'image, installer des paquets, lire les secrets root ou élever ses droits aussi facilement. Combiné à un filesystem en lecture seule et à des limites de ressources, cela applique le principe du **moindre privilège**.

## 5.4 Analyse d'images

| Image | Taille |
|-------|--------|
| `mcr.microsoft.com/dotnet/sdk:10.0` (référence TP) | ~800–900 Mo |
| `mcr.microsoft.com/dotnet/aspnet:10.0` (base runtime) | ~220 Mo |
| `productcatalog-api:1.0` (image finale mesurée) | **455 Mo** |

L'écart s'explique par le multi-stage : le SDK embarque le compilateur Roslyn, le CLI `dotnet`, les SDK cibles, MSBuild, les outils de test/publish et de nombreux packs. Aucun de ces éléments n'est nécessaire à l'exécution : seule la runtime ASP.NET Core et les dll publiées sont copiées dans l'étape `final`. On paie le coût du SDK **uniquement dans le cache de build**, jamais dans l'image poussée vers le registre ni déployée en production.

## 5.5 Correction de sécurité NuGet

Le `dotnet restore` signalait des avis `NU1902`/`NU1903` (CVE-2026-84008, élévation de complexité CPU sur `SignedCms.CheckSignature`) sur la dépendance transitive `System.Security.Cryptography.Pkcs 9.0.11`. La dépendance est désormais épinglée à **9.0.21** (version corrigée) dans `ProductCatalog.Api.csproj`. `dotnet list package --vulnerable --include-transitive` ne remonte plus aucune vulnérabilité pour l'API ni pour le projet de tests.

---

# 6. TP2 — Contrôle des versions (Git / GitHub)

## État local

```text
Historique de main (du plus ancien au plus récent) :
  Initial commit: ProductCatalog.Api avec Docker et Docker Compose (TP1)
  Ajout de l'endpoint GetProductById
  Renommage des routes: get-all-products et create-product        (depuis test)
  Changement du port API en 5020                                   (main)
  Changement du port API en 5010                                   (depuis work)
  Resolution du conflit: acceptation du port 5010 venant de work   (merge, 2 parents)
  Collaboration: ajout de l'endpoint DeleteProduct
  Collaboration: commentaire sur la suppression                    (depuis collab-branch)
  Test des pull requests !!!                                       (depuis collab-branch)
  Mise à jour du README et des exemples HTTP avec les endpoints TP2

Branches locales : main, test, work, collab-branch
```

Points clés observés :
- `.env`, `appsettings.Development.json`, `bin/`, `obj/`, `.vs/` sont bien ignorés (`git status --ignored`).
- Le merge de `test` dans `main` est un **fast-forward** (historique linéaire, pas de commit de fusion).
- Le merge de `work` dans `main` produit un **conflit de contenu** sur `API_PORT` (5020 vs 5010), résolu en acceptant la version entrante (`work` → **5010**), générant un commit de merge avec deux parents.
- `collab-branch` contient les commentaires de collaboration et la ligne `// Test des pull requests !!!` ; elle a été fusionnée en fast-forward dans `main`.

Remote configuré :

```text
origin  https://github.com/Karim1412/CatalogAPI (fetch/push)
```

⚠️ Le `git push -u origin main` a été tenté mais refusé avec une erreur **403** : le Git Credential Manager local est connecté au compte `chaymaberriche22-alt`, qui n'a pas les droits sur le dépôt de `Karim1412`. Il faut soit accepter l'invitation comme collaborateur, soit reconnecter Git avec le compte propriétaire (Windows → Gestionnaire d'identifiants → `git:https://github.com`, ou `git credential reject` puis nouvel authentification), puis relancer :

```powershell
git push -u origin main
git push -u origin test
git push -u origin work
git push -u origin collab-branch
```

La Pull Request se crée ensuite sur GitHub : `collab-branch` (source) → `main` (cible), puis « Merge pull request » / « Confirm merge ».

---

# 7. TP3 — CI/CD avec GitHub Actions

## 7.1 Structure du pipeline

`.github/workflows/ci-cd.yml` déclenche le pipeline sur `push` et `pull_request` vers `main` :

```text
[unit-tests] ──> [integration-test] ──> [build-and-push-docker]
  (InMemory)        (service SQL Server)      (uniquement push sur main)
```

| Job | Rôle | Dépendance |
|-----|------|------------|
| `unit-tests` | Restore/build + 2 tests xUnit InMemory, TRX + artefact + résumé | — |
| `integration-test` | Service Docker SQL Server 2022, 1 test de persistance réelle, TRX + artefact + résumé | `needs: [unit-tests]` |
| `build-and-push-docker` | Build multi-stage et push sur Docker Hub (`latest`, `sha`, `branch`) | `needs: [integration-test]`, `if: github.ref == 'refs/heads/main' && github.event_name == 'push'` |

Secrets requis dans le dépôt GitHub (Settings → Secrets and variables → Actions) : `DOCKERHUB_USERNAME` et `DOCKERHUB_TOKEN` (token Docker Hub **Read & Write**). Aucun secret n'est stocké dans Git.

## 7.2 Exécution locale des tests

```powershell
# Tests unitaires (aucune base requise) : 2 tests
dotnet test tests/ProductCatalog.Tests/ProductCatalog.Tests.csproj --filter "FullyQualifiedName~ProductUnitTests"

# Test d'intégration (SQL Server requis sur localhost,1433) : 1 test
docker run -d --name catalog-db -p 1433:1433 -e "ACCEPT_EULA=Y" `
  -e "MSSQL_SA_PASSWORD=DevOpsPass2026!#" -e "MSSQL_PID=Developer" -m 2g `
  mcr.microsoft.com/mssql/server:2022-latest

dotnet test tests/ProductCatalog.Tests/ProductCatalog.Tests.csproj `
  --filter "FullyQualifiedName~ProductIntegrationTests"
```

Résultats obtenus localement : **2/2 tests unitaires réussis**, **1/1 test d'intégration réussi**. Les rapports TRX sont générés dans `TestResults/UnitTests` et `TestResults/IntegrationTests` (non versionnés).

> Note d'implémentation : les routes `/api/products` (TP1) ont été conservées comme alias des routes renommées en TP2 afin que les tests du TP3 et les clients historiques fonctionnent ensemble. Le nom de la base InMemory est figé une seule fois par fixture : le code du TP qui appelle `Guid.NewGuid()` dans le lambda `UseInMemoryDatabase` créerait une base différente à chaque requête et ferait échouer le test de listing.

## 7.3 Compte rendu

**Q1 — Stratégie de test (unitaires vs intégration).**
Les 2 tests unitaires utilisent le provider EF **InMemory** : ils tournent en ~1 s, sans réseau ni conteneur, et s'exécutent sur la machine d'un développeur comme sur un runner nu. Le test d'intégration démarre une vraie instance SQL Server 2022 et valide la persistance de bout en bout (`POST` via l'API puis requête directe dans `Products`) : il faut ~3 s de plus (démarrage du service, création du schéma). Les unitaires ne peuvent pas suffire : ils ne détectent ni les erreurs de traduction LINQ→SQL, ni les contraintes de colonne (`HasMaxLength(30)`, `HasPrecision(10,2)`), ni les problèmes de connexion/transaction. En DevOps, ils donnent un feedback rapide sur la logique, tandis que l'intégration protège le contrat avec l'infrastructure réelle.

**Q2 — Service containers dans GitHub Actions.**
Le bloc `services:` demande au runner de démarrer un conteneur SQL Server **avant** les étapes du job, sur `localhost:1433`, avec `ACCEPT_EULA=Y` et un mot de passe fort. C'est l'équivalent du service `db` de `compose.yaml` (TP1), mais avec un cycle de vie limité au job. Le `--health-cmd` (`sqlcmd -Q "SELECT 1"`) avec `interval/timeout/retries` garantit que GitHub ne lance les tests qu'une fois SQL Server réellement apte à accepter des requêtes : sans ce healthcheck, un `depends_on`-like implicite laisserait partir les tests trop tôt (port ouvert mais moteur pas prêt) et produirait des échecs intermittents.

**Q3 — Architecture multi-jobs avec `needs`.**
Séparer les jobs permet d'exécuter les tests légers d'abord, et de ne payer le coût d'un conteneur SQL Server que si la logique de base est saine. Chaque job tourne sur une VM vierge : l'isolation évite qu'un état résiduel d'un job n'influence l'autre, et GitHub affiche un graphe de dépendances lisible (DAG). Les jobs peuvent aussi être parallélisés avec d'autres branches du graphe et ont des artefacts indépendants. Si le job 1 échoue, le job 2 est **ignoré** (`skipped`) par `needs` : on économise les minutes de runner et on ne publie pas d'image. Le job 3 est lui aussi ignoré, donc aucun push Docker Hub n'a lieu.

**Q4 — Allocation des ressources & Docker.**
Le conteneur SQL Server est instancié **uniquement dans le job `integration-test`**, via `services.sqlserver`. Le déclarer au niveau global n'existe pas dans la syntaxe Actions (les services sont toujours scopés à un job), et le mettre dans le job unitaire ferait démarrer une image de 2,34 Go pour des tests qui n'en ont pas besoin : gaspillage de temps, de RAM et de minutes de runner. C'est exactement le principe **Lean** : la ressource lourde n'est créée que pour le travail qui la nécessite, puis détruite avec le runner.

**Q5 — `if: always()` sur `upload-artifact`.**
Par défaut, une étape est exécutée seulement si toutes les étapes précédentes ont réussi. Si un test échoue, `dotnet test` retourne un code non nul et l'étape d'upload serait sautée : le fichier TRX contenant précisément la stack trace de la régression serait perdu. Avec `if: always()`, l'artefact est téléversé même en cas d'échec (et même si le job est annulé), ce qui permet de diagnostiquer la régression depuis l'onglet Artifacts. Même logique pour `dorny/test-reporter@v1`, qui doit publier le tableau rouge et non pas un rapport vide.

**Q6 — Directive `if` du job 3.**
`if: github.ref == 'refs/heads/main' && github.event_name == 'push'` limite la publication Docker Hub au cas « code fusionné sur la branche principale ». Une Pull Request (`github.event_name == 'pull_request'`) exécute bien les tests mais **ne publie jamais** d'image : on évite ainsi de polluer le registre avec des images non validées ou issues de branches non fusionnées. La condition `github.ref` protège aussi contre un push sur une autre branche.

**Q7 — Piliers CALMS implémentés.**
- **Culture** : revue de code via Pull Request, collaboration entre membres, secrets partagés chiffrés dans GitHub plutôt que dans Git.
- **Automation** : workflow déclenché automatiquement sur push/PR, restore/build/tests/TRX/artefacts et publication Docker sans intervention manuelle.
- **Lean** : séparation des jobs, service SQL Server uniquement là où nécessaire, cache NuGet/`setup-dotnet`, image finale allégée par le multi-stage, suppression du gaspillage (job 2 et 3 ignorés si le job 1 échoue).
- **Measurement** : rapports TRX, résumé `dorny/test-reporter`, artefacts téléchargeables, logs verbeux et healthchecks : l'état de la qualité est visible et mesurable à chaque exécution.
- **Sharing** : workflow versionné dans le dépôt, README documenté, artefacts et badges visibles par toute l'équipe.

---

*Vérification effectuée le 26/11/2026 : `docker compose config` valide, `docker build` réussi, endpoints `/health`, `GET`, `POST` et `DELETE` testés en conteneur, 3 tests xUnit exécutés avec succès (2 unitaires + 1 intégration), workflow YAML validé.*
