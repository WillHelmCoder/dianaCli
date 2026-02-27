# 🧠 NETBrain

> **Agent-Agnostic .NET Development Brain with DevOps Capabilities**

NETBrain es un agente de desarrollo autónomo para el ecosistema .NET que actúa como interfaz entre agentes de IA (Kimi, Claude, GPT, etc.) y herramientas de desarrollo .NET, incluyendo análisis de código, compilación, generación de código, DevOps y más.

![NETBrain Architecture](docs/architecture.png)

## 🎯 Visión

Crear el "cerebro" definitivo para desarrollo .NET - una herramienta que:
- Sea **agent-agnostic** pero optimizada para Kimi
- Funcione como **local-first** (no SaaS)
- Use **protocolos estandarizados** (NBP - NETBrain Protocol)
- Sea **extensible** mediante plugins
- Integre **DevOps nativamente**

## 🏗️ Arquitectura

```
┌─────────────────────────────────────────────────────────────────┐
│                     AGENT LAYER                                  │
│  Kimi ←→ Claude ←→ GPT ←→ Other Agents                          │
└─────────────────────────┬───────────────────────────────────────┘
                          │ NBP Protocol
┌─────────────────────────▼───────────────────────────────────────┐
│                    NETBrain SERVER                               │
│  ┌─────────────┐  ┌─────────────┐  ┌─────────────┐             │
│  │   Protocol  │  │    Brain    │  │ Orchestrator│             │
│  │   Handler   │  │   Engine    │  │             │             │
│  └─────────────┘  └─────────────┘  └─────────────┘             │
└─────────────────────────┬───────────────────────────────────────┘
                          │
┌─────────────────────────▼───────────────────────────────────────┐
│                    TOOLING LAYER                                 │
│  ┌──────────┐ ┌──────────┐ ┌──────────┐ ┌──────────┐           │
│  │  Roslyn  │ │  Docker  │ │   Git    │ │  K8s     │           │
│  │  (Code)  │ │ (Build)  │ │(Version) │ │(Deploy)  │           │
│  └──────────┘ └──────────┘ └──────────┘ └──────────┘           │
└─────────────────────────────────────────────────────────────────┘
```

## 🚀 Características

### Core
- ✅ **Protocolo NBP** (NETBrain Protocol) - Compatible con MCP
- ✅ **Análisis de proyectos** - Estructura, dependencias, métricas
- ✅ **Build Engine** - Compilación con cache y optimizaciones
- ✅ **Generación de código** - Usando Roslyn (C# syntax trees)
- ✅ **CLI Tool** - Interfaz de línea de comandos con Spectre.Console

### DevOps
- 🔄 Docker integration
- 🔄 Kubernetes support
- 🔄 CI/CD pipeline generation
- 🔄 Terraform/Helm support

### AI Integration
- 🔄 Vector DB para código semántico
- 🔄 Memory system
- 🔄 Advanced planning
- 🔄 Multi-agent support

## 📦 Estructura del Proyecto

```
NETBrain/
├── src/
│   ├── NETBrain.Core/          # Protocolo, modelos, brain engine
│   ├── NETBrain.Server/        # Servidor HTTP/gRPC
│   ├── NETBrain.CLI/           # Herramienta de línea de comandos
│   ├── NETBrain.Tools/         # Integraciones (Roslyn, Docker, Git)
│   └── NETBrain.Plugins/       # Sistema de plugins
├── dashboard/                   # Interfaz web React
├── tests/
└── docs/
```

## 🛠️ Instalación

### Requisitos
- .NET 8.0 SDK o superior
- Node.js 18+ (para el dashboard)
- Docker (opcional, para features de containerización)

### Paso 1: Clonar y construir

```bash
git clone https://github.com/tuusuario/NETBrain.git
cd NETBrain

# Restaurar paquetes
dotnet restore

# Compilar solución
dotnet build

# Publicar CLI como tool global
dotnet pack src/NETBrain.CLI/NETBrain.CLI.csproj
dotnet tool install --global --add-source ./src/NETBrain.CLI/nupkg NETBrain.CLI
```

### Paso 2: Iniciar el servidor

```bash
# Opción 1: Usando la CLI
netbrain server --port 5000

# Opción 2: Directamente con dotnet
dotnet run --project src/NETBrain.Server --urls http://localhost:5000
```

### Paso 3: Iniciar el dashboard

```bash
cd dashboard
npm install
npm run dev
```

## 🎮 Uso

### CLI

```bash
# Analizar un proyecto
netbrain analyze ./MiProyecto.csproj --type all

# Compilar
netbrain build ./MiSolucion.sln --configuration Release

# Generar código
netbrain generate class MiClase --namespace MiProyecto --output ./MiClase.cs
netbrain generate controller MiController --namespace MiProyecto.Controllers
netbrain generate service MiService --namespace MiProyecto.Services

# Ejecutar tests
netbrain test ./MiProyecto.Tests.csproj

# Iniciar servidor
netbrain server --port 5000
```

### API REST / NBP Protocol

```bash
# Health check
curl http://localhost:5000/api/nbp/health

# Listar herramientas disponibles
curl -X POST http://localhost:5000/api/nbp \
  -H "Content-Type: application/json" \
  -d '{
    "jsonrpc": "2.0",
    "id": "1",
    "method": "tools/list"
  }'

# Analizar proyecto
curl -X POST http://localhost:5000/api/nbp \
  -H "Content-Type: application/json" \
  -d '{
    "jsonrpc": "2.0",
    "id": "2",
    "method": "tools/call",
    "params": {
      "name": "dotnet_project_analyze",
      "arguments": {
        "projectPath": "./MiProyecto.csproj",
        "analysisType": "all"
      }
    }
  }'

# Generar código
curl -X POST http://localhost:5000/api/nbp \
  -H "Content-Type: application/json" \
  -d '{
    "jsonrpc": "2.0",
    "id": "3",
    "method": "tools/call",
    "params": {
      "name": "dotnet_code_generate",
      "arguments": {
        "template": "controller",
        "name": "ProductosController",
        "namespace": "MiApi.Controllers"
      }
    }
  }'
```

### Integración con Kimi

Para usar NETBrain con Kimi, configura el endpoint del servidor:

```json
{
  "nbp_endpoint": "http://localhost:5000/api/nbp",
  "tools": ["dotnet_project_analyze", "dotnet_build", "dotnet_code_generate"]
}
```

## 🔧 Herramientas Disponibles (NBP Tools)

| Tool | Descripción | Estado |
|------|-------------|--------|
| `dotnet_project_analyze` | Analiza estructura, dependencias y métricas | ✅ |
| `dotnet_build` | Compila proyectos con configuraciones | ✅ |
| `dotnet_code_generate` | Genera código C# usando Roslyn | ✅ |
| `docker_build` | Construye imágenes Docker | 🔄 |
| `k8s_deploy` | Despliega a Kubernetes | 🔄 |
| `git_operations` | Operaciones Git (commit, push, branch) | 🔄 |
| `nuget_manage` | Gestión de paquetes NuGet | 🔄 |

## 🧩 Sistema de Plugins

Los plugins permiten extender NETBrain con funcionalidades personalizadas:

```csharp
[NETBrainPlugin("MiPlugin", "1.0.0")]
public class MiPlugin : IPlugin
{
    public string Name => "MiPlugin";
    public string Version => "1.0.0";
    
    public Task<object> ExecuteAsync(Dictionary<string, object> parameters, 
        CancellationToken cancellationToken = default)
    {
        // Tu lógica aquí
        return Task.FromResult<object>(new { success = true });
    }
}
```

## 📊 Dashboard Web

El dashboard proporciona:
- Monitoreo del servidor en tiempo real
- Visualización de logs
- Gestión de herramientas
- Análisis de proyectos
- Estado de builds y despliegues

![Dashboard Preview](docs/dashboard-preview.png)

## 🔐 Seguridad

- Autenticación JWT (opcional)
- Rate limiting
- Validación de inputs
- Sandboxing de herramientas

## 🗺️ Roadmap

### Fase 1: Foundation ✅
- [x] Arquitectura base
- [x] Protocolo NBP
- [x] Code Analysis (Roslyn)
- [x] CLI funcional
- [x] Dashboard web

### Fase 2: Orchestration 🔄
- [ ] Build Engine completo
- [ ] Test Runner avanzado
- [ ] Git operations
- [ ] NuGet management

### Fase 3: DevOps 🔄
- [ ] Docker integration
- [ ] Kubernetes support
- [ ] CI/CD pipeline generation
- [ ] Terraform/Helm support

### Fase 4: Intelligence 🔄
- [ ] Vector DB (Qdrant/Pinecone)
- [ ] Memory system
- [ ] Advanced planning
- [ ] Multi-agent coordination

### Fase 5: Ecosystem 🔄
- [ ] IDE extensions (VS, VS Code, Rider)
- [ ] GitHub Actions integration
- [ ] Azure DevOps integration
- [ ] Marketplace de plugins

## 🤝 Contribuir

¡Las contribuciones son bienvenidas! Por favor lee [CONTRIBUTING.md](CONTRIBUTING.md) para más detalles.

1. Fork el repositorio
2. Crea una rama (`git checkout -b feature/AmazingFeature`)
3. Commit tus cambios (`git commit -m 'Add some AmazingFeature'`)
4. Push a la rama (`git push origin feature/AmazingFeature`)
5. Abre un Pull Request

## 📄 Licencia

Este proyecto está licenciado bajo la Licencia MIT - ver [LICENSE](LICENSE) para más detalles.

## 🙏 Agradecimientos

- [Roslyn](https://github.com/dotnet/roslyn) - .NET Compiler Platform
- [MCP](https://github.com/modelcontextprotocol) - Model Context Protocol (inspiración)
- [Spectre.Console](https://spectreconsole.net/) - Beautiful console apps
- [shadcn/ui](https://ui.shadcn.com/) - UI components

---

<p align="center">
  <strong>NETBrain</strong> - Desarrollo .NET potenciado por IA
  <br>
  <sub>Agent-Agnostic • Local-First • Protocol-Driven</sub>
</p>
