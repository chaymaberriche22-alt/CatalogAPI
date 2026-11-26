# ProductCatalog.Api — TP1 DevOps : Culture DevOps & Conteneurisation avec Docker

Microservice **ASP.NET Core 10 (Minimal API)** + **SQL Server 2022**, empaqueté en image Docker immuable et orchestré avec Docker Compose.

## 1. Arborescence

```text
product-catalog/
├── .dockerignore
├── .env                 # secrets locaux (NON versionné)
├── .env.example         # modèle versionné des variables requises
├── .gitignore
├── Dockerfile           # build multi-stage (SDK -> publish -> aspnet runtime)
├── README.md            # ce rapport
├── compose.yaml         # orchestration api + db + volume + réseau
└── src/
    └── ProductCatalog.Api/
        ├── Data/AppDbContext.cs
        ├── Models/Product.cs
        ├── Program.cs
        ├── appsettings.json
        └── ProductCatalog.Api.csproj
```

## 2. Démarrage rapide (Compose)

> **Attention** : si d'anciens conteneurs `catalog-api` / `catalog-db` existent déjà (même arrêtés), Compose ne peut pas réutiliser leurs noms. Supprimez-les au préalable :
> `docker rm -f catalog-api catalog-db`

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

Swagger : <http://localhost:5000/swagger> — le port est configurable via `API_PORT` dans `.env`.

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

## 5.5 Observation complémentaire

Le `dotnet restore` émet des avis `NU1902`/`NU1903` sur la dépendance transitive `System.Security.Cryptography.Pkcs 9.0.11`. Le build reste valide (0 erreur), mais en démarche DevOps ces alertes doivent être traitées (montée de version du package ou `NuGetAudit`) plutôt qu'ignorées.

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

*Vérification effectuée le 26/11/2026 : `docker compose config` valide, `docker build` réussi, endpoints `/health`, `GET`, `POST` et `DELETE` testés en conteneur.*
