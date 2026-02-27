# NETBrain Architecture

## Vision

NETBrain es un **Agente de Desarrollo .NET Autónomo** - un "cerebro" orquestador que actúa como interfaz entre agentes de IA (Kimi, Claude, GPT, etc.) y el ecosistema .NET completo, incluyendo código, infraestructura y DevOps.

> "Un clawbot para el desarrollo .NET - inteligente, autónomo y extensible"

## Core Principles

1. **Agent-Agnostic but Kimi-First**: Protocolos abiertos, optimizado para Kimi
2. **Local-First**: No SaaS, corre en tu infraestructura
3. **Protocol-Driven**: Comunicación mediante protocolos estandarizados
4. **Extensible**: Sistema de plugins para capacidades adicionales
5. **DevOps-Native**: CI/CD, infraestructura y operaciones integradas

## Architecture Overview

```
┌─────────────────────────────────────────────────────────────────────────────┐
│                           AGENT LAYER (External)                            │
│  ┌─────────┐  ┌─────────┐  ┌─────────┐  ┌─────────┐                        │
│  │  Kimi   │  │ Claude  │  │  GPT    │  │  Other  │                        │
│  └────┬────┘  └────┬────┘  └────┬────┘  └────┬────┘                        │
└───────┼────────────┼────────────┼────────────┼──────────────────────────────┘
        │            │            │            │
        └────────────┴──────┬─────┴────────────┘
                            │
┌───────────────────────────▼─────────────────────────────────────────────────┐
│                      PROTOCOL LAYER (HTTP/gRPC/Stdio)                       │
│  ┌─────────────────────────────────────────────────────────────────────┐   │
│  │  NETBrain Protocol (NBP) - JSON-RPC / MCP-compatible               │   │
│  │  - Tools: code_analyze, code_generate, build, test, deploy        │   │
│  │  - Resources: projects, files, configs, logs                      │   │
│  │  - Prompts: templates, scaffolding                              │   │
│  └─────────────────────────────────────────────────────────────────────┘   │
└───────────────────────────┬─────────────────────────────────────────────────┘
                            │
        ┌───────────────────┼───────────────────┐
        │                   │                   │
┌───────▼──────┐  ┌─────────▼─────────┐  ┌─────▼──────┐
│   BRAIN      │  │    ORCHESTRATOR   │  │   STORE    │
│   ENGINE     │  │                   │  │            │
│              │  │  ┌─────────────┐  │  │  ┌──────┐  │
│  ┌────────┐  │  │  │   Build     │  │  │  │Vector│  │
│  │Context │  │  │  │   Engine    │  │  │  │  DB  │  │
│  │Manager │  │  │  └─────────────┘  │  │  └──┬───┘  │
│  └────────┘  │  │  ┌─────────────┐  │  │     │      │
│  ┌────────┐  │  │  │ Test Runner │  │  │  ┌──▼──┐   │
│  │Planner │  │  │  └─────────────┘  │  │  │Code │   │
│  └────────┘  │  │  ┌─────────────┐  │  │  │Store│   │
│  ┌────────┐  │  │  │   Deploy    │  │  │  └──┬──┘   │
│  │Memory  │  │  │  │   Engine    │  │  │     │      │
│  └────────┘  │  │  └─────────────┘  │  │  ┌──▼──┐   │
│              │  │                   │  │  │State│   │
└──────────────┘  └───────────────────┘  │  │Store│   │
                                         │  └──┬──┘   │
                                         └─────┼──────┘
                                               │
┌──────────────────────────────────────────────┼──────────────────────────────┐
│                    TOOLING LAYER             │                              │
│  ┌──────────────┐ ┌──────────────┐ ┌─────────┴──────────┐ ┌──────────────┐ │
│  │  Code Tools  │ │  DevOps Tools│ │   Analysis Tools   │ │  Git Tools   │ │
│  │  ──────────  │ │  ─────────── │ │   ─────────────    │ │  ─────────   │ │
│  │  Roslyn      │ │  Docker      │ │  Roslyn Analyzers  │ │  LibGit2     │ │
│  │  Scriban     │ │  Kubernetes  │ │  Code Metrics      │ │  Git CLI     │ │
│  │  T4          │ │  Terraform   │ │  Complexity        │ │  GitHub API  │ │
│  │  Dotnet CLI  │ │  Helm        │ │  Dependencies      │ │  Azure DevOps│ │
│  └──────────────┘ └──────────────┘ └────────────────────┘ └──────────────┘ │
└─────────────────────────────────────────────────────────────────────────────┘
```

## Componentes

### 1. Protocol Layer (NBP - NETBrain Protocol)

Protocolo de comunicación basado en JSON-RPC, compatible con MCP (Model Context Protocol) de Anthropic pero extendido para capacidades .NET específicas.

**Endpoints:**
- `tools/list` - Listar herramientas disponibles
- `tools/call` - Ejecutar herramienta
- `resources/list` - Listar recursos
- `resources/read` - Leer recurso
- `prompts/list` - Listar prompts/templates
- `prompts/get` - Obtener prompt

**Tools Core:**
- `dotnet_project_analyze` - Analizar proyecto .NET
- `dotnet_code_generate` - Generar código C#
- `dotnet_build` - Compilar proyecto
- `dotnet_test` - Ejecutar tests
- `docker_build` - Construir imagen Docker
- `k8s_deploy` - Desplegar a Kubernetes
- `git_operations` - Operaciones Git
- `nuget_manage` - Gestión de paquetes NuGet

### 2. Brain Engine

**Context Manager**: Mantiene el contexto de la conversación y el estado del proyecto.

**Planner**: Descompone tareas complejas en pasos ejecutables.

**Memory**: Almacena conocimiento aprendido de interacciones previas.

### 3. Orchestrator

**Build Engine**: Orquesta compilaciones, maneja dependencias, cache.

**Test Runner**: Ejecuta tests, genera reportes, cobertura.

**Deploy Engine**: Maneja despliegues a múltiples entornos.

### 4. Tooling Layer

Integraciones con herramientas del ecosistema .NET:
- **Roslyn**: Análisis y generación de código
- **Docker/Kubernetes**: Containerización y orquestación
- **Terraform/Helm**: Infraestructura como código
- **Git**: Control de versiones

### 5. Store Layer

**Vector DB**: Almacenamiento semántico de código y documentación.

**Code Store**: Almacenamiento estructurado de proyectos.

**State Store**: Estado del sistema y sesiones.

## Flujo de Trabajo Típico

```
1. Agent (Kimi) envía solicitud via NBP
   ↓
2. Protocol Layer parsea y valida
   ↓
3. Brain Engine determina plan de acción
   ↓
4. Orchestrator ejecuta pasos
   ↓
5. Tooling Layer interactúa con herramientas .NET
   ↓
6. Resultados se almacenan en Store Layer
   ↓
7. Respuesta se envía al Agent via NBP
```

## Estructura del Proyecto

```
NETBrain/
├── src/
│   ├── NETBrain.Core/              # Núcleo del sistema
│   │   ├── Protocol/               # Implementación NBP
│   │   ├── Brain/                  # Brain Engine
│   │   ├── Orchestration/          # Orchestrator
│   │   └── Models/                 # Modelos de datos
│   │
│   ├── NETBrain.Server/            # Servidor HTTP/gRPC
│   │   ├── Controllers/
│   │   ├── Hub/
│   │   └── Middleware/
│   │
│   ├── NETBrain.CLI/               # Herramienta de línea de comandos
│   │   ├── Commands/
│   │   └── Handlers/
│   │
│   ├── NETBrain.Tools/             # Integraciones con herramientas
│   │   ├── CodeAnalysis/
│   │   ├── DevOps/
│   │   └── Git/
│   │
│   └── NETBrain.Plugins/           # Sistema de plugins
│       └── Contracts/
│
├── tests/
│   ├── NETBrain.Core.Tests/
│   └── NETBrain.Integration.Tests/
│
├── docs/
│   ├── protocol-spec.md
│   └── api-reference.md
│
└── samples/
    └── DemoProject/
```

## Tecnologías

- **.NET 9**: Plataforma base
- **ASP.NET Core**: Servidor HTTP/gRPC
- **Roslyn**: Análisis de código C#
- **Docker.DotNet**: Integración Docker
- **KubernetesClient**: Integración K8s
- **LibGit2Sharp**: Integración Git
- **Qdrant.Client**: Vector DB (opcional)
- **Spectre.Console**: CLI bonito
- **SignalR**: Comunicación real-time

## Roadmap

### Fase 1: Foundation (MVP)
- [x] Arquitectura base
- [ ] Protocol Layer básico
- [ ] Code Analysis con Roslyn
- [ ] CLI tool funcional
- [ ] Integración básica con Kimi

### Fase 2: Orchestration
- [ ] Build Engine completo
- [ ] Test Runner
- [ ] Git operations
- [ ] NuGet management

### Fase 3: DevOps
- [ ] Docker integration
- [ ] Kubernetes support
- [ ] CI/CD pipeline generation
- [ ] Terraform/Helm support

### Fase 4: Intelligence
- [ ] Vector DB para código
- [ ] Memory system
- [ ] Advanced planning
- [ ] Plugin system

### Fase 5: Ecosystem
- [ ] IDE extensions (VS, VS Code, Rider)
- [ ] GitHub Actions integration
- [ ] Azure DevOps integration
- [ ] Community plugins
