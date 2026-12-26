using System;
using System.Reflection;
using NUnit.Framework;
using Project.Foundation.Spatial;
using Project.Import.Osm;
using Project.Map.Cache;
using Project.Map.Osm;
using Project.RoadNetwork;

namespace Project.Tests.EditMode
{
    [TestFixture]
    [Category("Architecture")]
    public class OsmCacheKeyAndMetadataTests
    {
        private const string SampleOsmXmlA = @"<?xml version='1.0' encoding='UTF-8'?>
<osm version='0.6'>
  <node id='1' lat='21.028500' lon='105.854400'/>
  <node id='2' lat='21.028600' lon='105.854500'/>
  <way id='10'><nd ref='1'/><nd ref='2'/><tag k='highway' v='residential'/><tag k='name' v='Street A'/></way>
</osm>";

        private const string SampleOsmXmlB = @"<?xml version='1.0' encoding='UTF-8'?>
<osm version='0.6'>
  <node id='1' lat='21.028500' lon='105.854400'/>
  <node id='2' lat='21.028600' lon='105.854500'/>
  <way id='10'><nd ref='1'/><nd ref='2'/><tag k='highway' v='residential'/><tag k='name' v='Street B'/></way>
</osm>";

        [Test]
        public void OsmRequestCacheKey_IsDeterministic_MatchesLocalOsmCache_AndPreservesLockedDigests()
        {
            var hoanKiem = new GeoAreaRequest(21.028511, 105.854444, 200f);
            var nguyenTrai = new GeoAreaRequest(20.995620, 105.809100, 200f);

            string key1 = OsmRequestCacheKey.Compute(hoanKiem);
            string key2 = OsmRequestCacheKey.Compute(hoanKiem);
            string legacyKey = LocalOsmCache.ComputeCacheKey(hoanKiem);

            Assert.AreEqual(64, key1.Length, "SHA-256 hex cache key must be 64 characters.");
            Assert.AreEqual(key1, key2, "OsmRequestCacheKey.Compute must be deterministic.");
            Assert.AreEqual(key1, legacyKey, "LocalOsmCache.ComputeCacheKey must match OsmRequestCacheKey.Compute.");

            // Exact legacy cache keys locked against P0 characterization baselines
            Assert.AreEqual("8a57287ed61719a4237065002cb5abd4b41880eb1d9ab44e2793c5d370f92f30", key1);
            Assert.AreEqual("413244983fa90a6d60f263b48986b377823d9bd76f447fe14f56b71fb29a858d",
                OsmRequestCacheKey.Compute(nguyenTrai));
        }

        [Test]
        public void OsmRequestCacheKey_SensitivityMatchesExistingKeyFields()
        {
            var baseline = new GeoAreaRequest(21.028511, 105.854444, 200f, includeBuildings: false, includeVegetation: false, profileId: "Default", forceRefresh: false, roadWidthScale: 1.0f);
            string baseKey = OsmRequestCacheKey.Compute(baseline);

            // Non-key request options must not change cache key
            var nonKeyVariant = new GeoAreaRequest(21.028511, 105.854444, 200f, includeBuildings: false, includeVegetation: false, profileId: "VN_Realistic", forceRefresh: true, roadWidthScale: 1.25f);
            Assert.AreEqual(baseKey, OsmRequestCacheKey.Compute(nonKeyVariant),
                "ProfileId, ForceRefresh, and RoadWidthScale must not perturb the cache key.");

            // Significant key dimensions must produce distinct keys
            Assert.AreNotEqual(baseKey, OsmRequestCacheKey.Compute(new GeoAreaRequest(21.029511, 105.854444, 200f)));
            Assert.AreNotEqual(baseKey, OsmRequestCacheKey.Compute(new GeoAreaRequest(21.028511, 105.855444, 200f)));
            Assert.AreNotEqual(baseKey, OsmRequestCacheKey.Compute(new GeoAreaRequest(21.028511, 105.854444, 400f)));
            Assert.AreNotEqual(baseKey, OsmRequestCacheKey.Compute(new GeoAreaRequest(21.028511, 105.854444, 200f, includeBuildings: true)));
            Assert.AreNotEqual(baseKey, OsmRequestCacheKey.Compute(new GeoAreaRequest(21.028511, 105.854444, 200f, includeVegetation: true)));
        }

        [Test]
        public void FoundationGeoAreaRequest_HasZeroCacheKeyMethodsOrProperties()
        {
            Type requestType = typeof(GeoAreaRequest);
            MemberInfo[] members = requestType.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);

            foreach (MemberInfo member in members)
            {
                Assert.IsFalse(
                    member.Name.IndexOf("CacheKey", StringComparison.OrdinalIgnoreCase) >= 0,
                    $"GeoAreaRequest must remain free of cache-key generation (found member '{member.Name}').");
            }
        }

        [Test]
        public void MapMetadataFactory_SeparatesCacheKeyContentHashAndDatasetVersion_WhilePreservingSourceHash()
        {
            var reqA = new GeoAreaRequest(21.028511, 105.854444, 200f);
            var reqB = new GeoAreaRequest(21.028511, 105.854444, 400f);

            OsmRawDocument docA = OsmXmlReader.Read(SampleOsmXmlA, reqA);
            OsmRawDocument docB = OsmXmlReader.Read(SampleOsmXmlB, reqA);
            OsmRawDocument docAReqB = OsmXmlReader.Read(SampleOsmXmlA, reqB);

            MapMetadata metaA = MapMetadataFactory.Create(docA, SampleOsmXmlA, reqA);
            MapMetadata metaB = MapMetadataFactory.Create(docB, SampleOsmXmlB, reqA);
            MapMetadata metaAReqB = MapMetadataFactory.Create(docAReqB, SampleOsmXmlA, reqB);

            // Same request, different XML content -> same CacheKey & legacy SourceHash, distinct SourceContentHash
            Assert.AreEqual(OsmRequestCacheKey.Compute(reqA), metaA.CacheKey);
            Assert.AreEqual(metaA.CacheKey, metaA.SourceHash, "Request-backed SourceHash must preserve CacheKey compatibility.");
            Assert.AreEqual(metaA.CacheKey, metaB.CacheKey);
            Assert.AreEqual(metaA.SourceHash, metaB.SourceHash);
            Assert.AreEqual(64, metaA.SourceContentHash.Length);
            Assert.AreNotEqual(metaA.SourceContentHash, metaB.SourceContentHash,
                "SourceContentHash must vary when XML payload changes even for the same request.");
            Assert.AreNotEqual(metaA.CacheKey, metaA.SourceContentHash,
                "CacheKey and SourceContentHash must be distinct provenance fields.");

            // Different request, identical XML content -> different CacheKey, identical SourceContentHash
            Assert.AreNotEqual(metaA.CacheKey, metaAReqB.CacheKey);
            Assert.AreEqual(metaA.SourceContentHash, metaAReqB.SourceContentHash,
                "SourceContentHash must depend only on XML content, not request parameters.");

            // DatasetVersion populated
            Assert.AreEqual(MapMetadataFactory.CurrentDatasetVersion, metaA.DatasetVersion);
        }

        [Test]
        public void MapMetadataFactory_WithoutRequest_LeavesCacheKeyEmpty_AndPreservesLegacySourceHash()
        {
            OsmRawDocument rawDoc = OsmXmlReader.Read(SampleOsmXmlA, request: null);
            MapMetadata meta = MapMetadataFactory.Create(rawDoc, SampleOsmXmlA, request: null);

            Assert.AreEqual(string.Empty, meta.CacheKey, "CacheKey must be empty when no GeoAreaRequest is provided.");
            Assert.AreEqual(MapMetadataFactory.ComputeContentHash(SampleOsmXmlA), meta.SourceContentHash);
            Assert.AreEqual(64, meta.SourceContentHash.Length);
            Assert.AreEqual(SampleOsmXmlA.GetHashCode().ToString("x8"), meta.SourceHash,
                "Request-less SourceHash must preserve legacy hex hash compatibility.");
            Assert.AreEqual(MapMetadataFactory.CurrentDatasetVersion, meta.DatasetVersion);
        }

        [Test]
        public void OsmToRoadNetworkParser_PopulatesSeparatedMetadataViaFactory()
        {
            var req = new GeoAreaRequest(21.028511, 105.854444, 200f);
            RoadNetworkData data = new OsmToRoadNetworkParser().Parse(SampleOsmXmlA, req);

            Assert.IsNotNull(data);
            Assert.IsNotNull(data.Metadata);
            Assert.AreEqual(OsmRequestCacheKey.Compute(req), data.Metadata.CacheKey);
            Assert.AreEqual(data.Metadata.CacheKey, data.Metadata.SourceHash);
            Assert.AreEqual(MapMetadataFactory.ComputeContentHash(SampleOsmXmlA), data.Metadata.SourceContentHash);
            Assert.AreEqual(MapMetadataFactory.CurrentDatasetVersion, data.Metadata.DatasetVersion);
        }
    }
}
