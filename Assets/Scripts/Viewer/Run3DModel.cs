using System.Collections.Generic;
using Newtonsoft.Json;

namespace SirRobin.Viewer
{
    // POCO mirror of the "sirrobin-run3d/2" export (src/sirrobin/render.py:collect_run3d).
    // Newtonsoft maps snake_case JSON keys via [JsonProperty]; unmapped keys (e.g. "events")
    // are ignored, which is fine for the read client.
    //
    // /2 adds the vertical axis: creatures carry a depth "z" in [0, depth_m] (0 = surface,
    // depth_m = seabed) plus an "on_seabed" flag; the header carries "depth_m" (column extent)
    // and "grid_layers". Food material stays a 2D rows x cols top-down (depth-summed) floor.
    public class Run3D
    {
        [JsonProperty("format")] public string Format;
        [JsonProperty("width_m")] public float WidthM;
        [JsonProperty("height_m")] public float HeightM;
        [JsonProperty("depth_m")] public float DepthM;
        [JsonProperty("current_m_s")] public float[] CurrentMS;
        [JsonProperty("grid_cols")] public int GridCols;
        [JsonProperty("grid_rows")] public int GridRows;
        [JsonProperty("grid_layers")] public int GridLayers;
        [JsonProperty("ticks_per_frame")] public int TicksPerFrame;
        [JsonProperty("frames")] public List<Frame3D> Frames;
    }

    public class Frame3D
    {
        private List<List<float>> foodMaterialGrid;
        private List<List<float>> detritalMaterialGrid;
        private bool hasCanonicalFoodMaterialGrid;
        private bool hasCanonicalDetritalMaterialGrid;

        [JsonProperty("step")] public int Step;
        [JsonProperty("time_s")] public float TimeS;
        [JsonProperty("creatures")] public List<Creature3D> Creatures;
        [JsonProperty("food_material_grid", ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<List<float>> FoodMaterialGrid
        {
            get { return foodMaterialGrid; }
            set
            {
                foodMaterialGrid = value;
                hasCanonicalFoodMaterialGrid = true;
            }
        }
        [JsonProperty("producer_grid")]
        private List<List<float>> LegacyProducerGrid
        {
            set
            {
                if (!hasCanonicalFoodMaterialGrid)
                    foodMaterialGrid = value;
            }
        }
        [JsonProperty("zooplankton_grid")] public List<List<float>> ZooplanktonGrid;
        [JsonProperty("detrital_material_grid", ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<List<float>> DetritalMaterialGrid
        {
            get { return detritalMaterialGrid; }
            set
            {
                detritalMaterialGrid = value;
                hasCanonicalDetritalMaterialGrid = true;
            }
        }
        [JsonProperty("dissolved_grid")]
        private List<List<float>> LegacyDissolvedGrid
        {
            set
            {
                if (!hasCanonicalDetritalMaterialGrid)
                    detritalMaterialGrid = value;
            }
        }
        [JsonProperty("births")] public int Births;
        [JsonProperty("deaths")] public int Deaths;
        [JsonProperty("events")] public List<string> Events;
        [JsonProperty("diagnostics")] public RuntimeDiagnostics Diagnostics;
        [JsonProperty("energy")] public EnergyInfo Energy;
    }

    public class RuntimeDiagnostics
    {
        [JsonProperty("observed_session")] public RuntimeObservationCounters ObservedSession;
    }

    public class RuntimeObservationCounters
    {
        [JsonProperty("mutated_births")] public int MutatedBirths;
        [JsonProperty("mutation_events")] public int MutationEvents;
        [JsonProperty("parameter_mutation_events")] public int ParameterMutationEvents;
        [JsonProperty("topology_mutation_events")] public int TopologyMutationEvents;
    }

    public class EnergyInfo
    {
        [JsonProperty("organism_chemical_j")] public double? OrganismChemicalJ;
        [JsonProperty("kinetic_j")] public double KineticJ;
        [JsonProperty("environmental_output_j")] public double? EnvironmentalOutputJ;
        [JsonProperty("food_input_j")] public double? FoodInputJ;
        [JsonProperty("stored_chemical_j")] public double? LegacyStoredChemicalJ;
        [JsonProperty("dissipation_j")] public double? LegacyDissipationJ;
        [JsonProperty("light_input_j")] public double? LegacyLightInputJ;
    }

    public class Creature3D
    {
        [JsonProperty("id")] public int Id;
        [JsonProperty("lineage")] public string Lineage;
        [JsonProperty("generation")] public int Generation;
        [JsonProperty("mutated_at_birth")] public bool MutatedAtBirth;
        [JsonProperty("mutation_kind")] public string MutationKind;
        [JsonProperty("mutation_count")] public int MutationCount;
        [JsonProperty("mutation_summary")] public string MutationSummary;
        [JsonProperty("mass")] public float Mass;
        [JsonProperty("x")] public float X;
        [JsonProperty("y")] public float Y;
        [JsonProperty("z")] public float Z;                 // sim depth in [0, depth_m]; 0 = surface
        [JsonProperty("on_seabed")] public bool OnSeabed;   // resting on the seabed floor
        [JsonProperty("age_s")] public float AgeS;           // sim-seconds since birth
        [JsonProperty("yaw")] public float Yaw;
        [JsonProperty("yaw_rate")] public float YawRate;
        [JsonProperty("sideslip")] public float Sideslip;
        [JsonProperty("actuating")] public bool Actuating;
        [JsonProperty("turning")] public bool Turning;
        [JsonProperty("breeder")] public bool Breeder;
        [JsonProperty("birth_ready")] public bool BirthReady;
        [JsonProperty("reproductive")] public float Reproductive;
        [JsonProperty("construction_material_q")] public long ConstructionMaterialQ;
        [JsonProperty("chemical_energy_j")] public double ChemicalEnergyJ;
        [JsonProperty("reserve")] public float LegacyReserve;
        [JsonProperty("modules")] public List<Module3D> Modules;
    }

    // Ellipsoid: semi-axes a (along-body/forward), b (lateral), c (vertical);
    // body-frame centre offset (cx forward, cy lateral, cz vertical); in-plane orientation.
    public class Module3D
    {
        [JsonProperty("a")] public float A;
        [JsonProperty("b")] public float B;
        [JsonProperty("c")] public float C;
        [JsonProperty("cx")] public float Cx;
        [JsonProperty("cy")] public float Cy;
        [JsonProperty("cz")] public float Cz;   // planar in this tranche (0.0)
        [JsonProperty("orient")] public float Orient;
    }
}
