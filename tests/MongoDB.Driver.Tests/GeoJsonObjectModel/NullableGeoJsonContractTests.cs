/* Copyright 2010-present MongoDB Inc.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 * http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

// NullabilityInfoContext does not exist on net472, so these contract tests are compiled out there;
// net472 relies on the four-TFM library build (zero warnings) for annotation coverage.
#if NET6_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.GeoJsonObjectModel;
using MongoDB.Driver.GeoJsonObjectModel.Serializers;
using Xunit;
using Geographic = MongoDB.Driver.GeoJsonObjectModel.GeoJson2DGeographicCoordinates;

namespace MongoDB.Driver.Tests.GeoJsonObjectModel
{
    // Contract tests for the nullable rollout of the MongoDB.Driver GeoJSON object model (GeoJsonObjectModel/**):
    // annotations that encode a deliberate decision must be visible to consumers through reflection.
    // These tests never connect to a server.
    public class NullableGeoJsonContractTests
    {
        private static readonly NullabilityInfoContext __context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, int index) =>
            __context.Create(method.GetParameters()[index]);

        private static NullabilityInfo Return(MethodInfo method) =>
            __context.Create(method.ReturnParameter);

        private static NullabilityInfo Property(Type type, string name)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(property);
        }

        private static MethodInfo Method(Type type, string name, params Type[] parameterTypes)
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static, parameterTypes);
            method.Should().NotBeNull($"{type.Name}.{name} should exist");
            return method;
        }

        private static ConstructorInfo Constructor(Type type, params Type[] parameterTypes)
        {
            var ctor = type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, parameterTypes);
            ctor.Should().NotBeNull($"{type.Name} constructor should exist");
            return ctor;
        }

        // Generic composite types are inspected on their open definitions. Elements typed as a nested composite
        // (for example the holes of a polygon) are checked through GenericTypeArguments. Elements typed as the bare
        // type parameter TCoordinates are not: NullabilityInfoContext reports Unknown for them on some TFMs, and their
        // non-nullness comes from the constraint (TCoordinates : GeoJsonCoordinates) plus the zero-warning library build.
        private static ConstructorInfo OpenConstructor(Type genericTypeDefinition, int parameterCount)
        {
            var ctor = genericTypeDefinition.GetConstructors().SingleOrDefault(c => c.GetParameters().Length == parameterCount);
            ctor.Should().NotBeNull($"{genericTypeDefinition.Name} constructor with {parameterCount} parameter(s) should exist");
            return ctor;
        }

        private static GeoJson2DGeographicCoordinates Position(double longitude, double latitude) =>
            new GeoJson2DGeographicCoordinates(longitude, latitude);

        private static GeoJson2DGeographicCoordinates[] RingPositions() =>
            new[] { Position(0, 0), Position(1, 0), Position(1, 1), Position(0, 0) };

        private static GeoJsonLinearRingCoordinates<GeoJson2DGeographicCoordinates> Ring() =>
            new GeoJsonLinearRingCoordinates<GeoJson2DGeographicCoordinates>(RingPositions());

        // ---- GeoJsonObjectType (directive only) ----

        [Fact]
        public void GeoJsonObjectType_should_be_unchanged()
        {
            Enum.GetNames(typeof(GeoJsonObjectType)).Should().Equal(
                "Feature", "FeatureCollection", "GeometryCollection", "LineString", "MultiLineString", "MultiPoint", "MultiPolygon", "Point", "Polygon");
        }

        // ---- GeoJsonCoordinates (abstract base) ----

        [Fact]
        public void GeoJsonCoordinates_equality_members_should_accept_null()
        {
            var type = typeof(GeoJsonCoordinates);
            Property(type, nameof(GeoJsonCoordinates.Values)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(GeoJsonCoordinates.Values)).ElementType.Should().BeNull("Values is a ReadOnlyCollection<double>, not an array");
            Param(Method(type, nameof(object.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, nameof(object.Equals), type), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var equality = Method(type, "op_Equality", type, type);
            Param(equality, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(equality, 1).WriteState.Should().Be(NullabilityState.Nullable);
            var inequality = Method(type, "op_Inequality", type, type);
            Param(inequality, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(inequality, 1).WriteState.Should().Be(NullabilityState.Nullable);

            GeoJsonCoordinates coordinates = Position(1, 2);
            GeoJsonCoordinates nullCoordinates = null;
            coordinates.Equals((object)null).Should().BeFalse();
            coordinates.Equals((GeoJsonCoordinates)null).Should().BeFalse();
            (coordinates == null).Should().BeFalse();
            (null == coordinates).Should().BeFalse();
            (coordinates != null).Should().BeTrue();
            (nullCoordinates == null).Should().BeTrue();
            (nullCoordinates != null).Should().BeFalse();
            coordinates.Equals(new GeoJson2DCoordinates(1, 2)).Should().BeFalse("equality requires the same concrete type");
        }

        // ---- 2D/3D coordinate types ----

        public static IEnumerable<object[]> CoordinateTypes()
        {
            yield return new object[] { typeof(GeoJson2DCoordinates), new double[] { 1, 2 } };
            yield return new object[] { typeof(GeoJson2DGeographicCoordinates), new double[] { 1, 2 } };
            yield return new object[] { typeof(GeoJson2DProjectedCoordinates), new double[] { 1, 2 } };
            yield return new object[] { typeof(GeoJson3DCoordinates), new double[] { 1, 2, 3 } };
            yield return new object[] { typeof(GeoJson3DGeographicCoordinates), new double[] { 1, 2, 3 } };
            yield return new object[] { typeof(GeoJson3DProjectedCoordinates), new double[] { 1, 2, 3 } };
        }

        [Theory]
        [MemberData(nameof(CoordinateTypes))]
        public void Coordinate_types_should_expose_non_null_values_and_accept_null_in_equality(Type type, double[] values)
        {
            Property(type, nameof(GeoJsonCoordinates.Values)).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.Values");
            Param(Method(type, nameof(object.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable, $"{type.Name}.Equals(object)");
            Method(type, nameof(object.ToString), Type.EmptyTypes).DeclaringType.Should().Be(typeof(object), $"{type.Name} does not override ToString");

            var ctor = Constructor(type, values.Select(_ => typeof(double)).ToArray());
            var coordinates = (GeoJsonCoordinates)ctor.Invoke(values.Cast<object>().ToArray());
            var same = (GeoJsonCoordinates)ctor.Invoke(values.Cast<object>().ToArray());
            coordinates.Values.Should().Equal(values);
            coordinates.Equals((object)null).Should().BeFalse();
            coordinates.Equals((GeoJsonCoordinates)null).Should().BeFalse();
            coordinates.Equals(same).Should().BeTrue();
            (coordinates == same).Should().BeTrue();
            coordinates.GetHashCode().Should().Be(same.GetHashCode());
            coordinates.ToString().Should().Be(type.FullName);
        }

        [Fact]
        public void Coordinate_types_named_accessors_should_read_the_values()
        {
            var geographic2D = new GeoJson2DGeographicCoordinates(1, 2);
            geographic2D.Longitude.Should().Be(1);
            geographic2D.Latitude.Should().Be(2);
            var projected3D = new GeoJson3DProjectedCoordinates(1, 2, 3);
            projected3D.Easting.Should().Be(1);
            projected3D.Northing.Should().Be(2);
            projected3D.Altitude.Should().Be(3);
        }

        // ---- composite coordinate types ----

        [Fact]
        public void GeoJsonLineStringCoordinates_should_guard_positions()
        {
            var type = typeof(GeoJsonLineStringCoordinates<>);
            var ctor = OpenConstructor(type, 1);
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, "Positions").ReadState.Should().Be(NullabilityState.NotNull);

            var exception = Record.Exception(() => new GeoJsonLineStringCoordinates<GeoJson2DGeographicCoordinates>(null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("positions");
            exception = Record.Exception(() => new GeoJsonLineStringCoordinates<GeoJson2DGeographicCoordinates>(new[] { Position(0, 0), null }));
            exception.Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("positions");

            var lineString = new GeoJsonLineStringCoordinates<GeoJson2DGeographicCoordinates>(new[] { Position(0, 0), Position(1, 1) });
            lineString.Positions.Should().Equal(Position(0, 0), Position(1, 1));
            lineString.Equals(null).Should().BeFalse();
            lineString.Equals(lineString).Should().BeTrue();
        }

        [Fact]
        public void GeoJsonLinearRingCoordinates_should_guard_positions()
        {
            var ctor = OpenConstructor(typeof(GeoJsonLinearRingCoordinates<>), 1);
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);

            var exception = Record.Exception(() => new GeoJsonLinearRingCoordinates<GeoJson2DGeographicCoordinates>(null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("positions");
            exception = Record.Exception(() => new GeoJsonLinearRingCoordinates<GeoJson2DGeographicCoordinates>(new[] { Position(0, 0), Position(1, 0), null, Position(0, 0) }));
            exception.Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("positions");

            var ring = Ring();
            ring.Positions.Should().HaveCount(4);
            ring.Equals(null).Should().BeFalse();
        }

        [Fact]
        public void GeoJsonPolygonCoordinates_should_guard_exterior_and_holes()
        {
            var type = typeof(GeoJsonPolygonCoordinates<>);
            var exteriorOnly = OpenConstructor(type, 1);
            Param(exteriorOnly, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var withHoles = OpenConstructor(type, 2);
            Param(withHoles, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(withHoles, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(withHoles, 1).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull, "a null hole is rejected");
            Property(type, "Exterior").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "Holes").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "Holes").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            var exception = Record.Exception(() => new GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>(null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("exterior");
            exception = Record.Exception(() => new GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>(null, Array.Empty<GeoJsonLinearRingCoordinates<GeoJson2DGeographicCoordinates>>()));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("exterior");
            exception = Record.Exception(() => new GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>(Ring(), null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("holes");
            exception = Record.Exception(() => new GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>(Ring(), new GeoJsonLinearRingCoordinates<GeoJson2DGeographicCoordinates>[] { null }));
            exception.Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("holes");

            var exterior = Ring();
            var polygon = new GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>(exterior);
            polygon.Exterior.Should().BeSameAs(exterior);
            polygon.Holes.Should().BeEmpty();
            polygon.Equals(null).Should().BeFalse();
        }

        [Fact]
        public void GeoJsonMultiPointCoordinates_should_guard_positions()
        {
            var type = typeof(GeoJsonMultiPointCoordinates<>);
            var ctor = OpenConstructor(type, 1);
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, "Positions").ReadState.Should().Be(NullabilityState.NotNull);

            var exception = Record.Exception(() => new GeoJsonMultiPointCoordinates<GeoJson2DGeographicCoordinates>(null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("positions");
            exception = Record.Exception(() => new GeoJsonMultiPointCoordinates<GeoJson2DGeographicCoordinates>(new GeoJson2DGeographicCoordinates[] { null }));
            exception.Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("positions");

            var multiPoint = new GeoJsonMultiPointCoordinates<GeoJson2DGeographicCoordinates>(new[] { Position(0, 0) });
            multiPoint.Positions.Should().Equal(Position(0, 0));
            multiPoint.Equals(null).Should().BeFalse();
        }

        [Fact]
        public void GeoJsonMultiLineStringCoordinates_should_guard_line_strings()
        {
            var type = typeof(GeoJsonMultiLineStringCoordinates<>);
            var ctor = OpenConstructor(type, 1);
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 0).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, "LineStrings").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "LineStrings").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            var exception = Record.Exception(() => new GeoJsonMultiLineStringCoordinates<GeoJson2DGeographicCoordinates>(null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("lineStrings");
            exception = Record.Exception(() => new GeoJsonMultiLineStringCoordinates<GeoJson2DGeographicCoordinates>(new GeoJsonLineStringCoordinates<GeoJson2DGeographicCoordinates>[] { null }));
            exception.Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("lineStrings");

            var lineString = new GeoJsonLineStringCoordinates<GeoJson2DGeographicCoordinates>(new[] { Position(0, 0), Position(1, 1) });
            var multiLineString = new GeoJsonMultiLineStringCoordinates<GeoJson2DGeographicCoordinates>(new[] { lineString });
            multiLineString.LineStrings.Should().Equal(lineString);
            multiLineString.Equals(null).Should().BeFalse();
        }

        [Fact]
        public void GeoJsonMultiPolygonCoordinates_should_guard_polygons()
        {
            var type = typeof(GeoJsonMultiPolygonCoordinates<>);
            var ctor = OpenConstructor(type, 1);
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 0).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, "Polygons").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "Polygons").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            var exception = Record.Exception(() => new GeoJsonMultiPolygonCoordinates<GeoJson2DGeographicCoordinates>(null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("polygons");
            exception = Record.Exception(() => new GeoJsonMultiPolygonCoordinates<GeoJson2DGeographicCoordinates>(new GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>[] { null }));
            exception.Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("polygons");

            var polygon = new GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>(Ring());
            var multiPolygon = new GeoJsonMultiPolygonCoordinates<GeoJson2DGeographicCoordinates>(new[] { polygon });
            multiPolygon.Polygons.Should().Equal(polygon);
            multiPolygon.Equals(null).Should().BeFalse();
        }

        [Fact]
        public void Composite_coordinate_types_should_keep_reference_equality()
        {
            foreach (var type in new[]
            {
                typeof(GeoJsonLineStringCoordinates<>),
                typeof(GeoJsonLinearRingCoordinates<>),
                typeof(GeoJsonPolygonCoordinates<>),
                typeof(GeoJsonMultiPointCoordinates<>),
                typeof(GeoJsonMultiLineStringCoordinates<>),
                typeof(GeoJsonMultiPolygonCoordinates<>)
            })
            {
                Method(type, nameof(object.Equals), typeof(object)).DeclaringType.Should().Be(typeof(object), $"{type.Name} does not override Equals");
                Method(type, nameof(object.GetHashCode), Type.EmptyTypes).DeclaringType.Should().Be(typeof(object), $"{type.Name} does not override GetHashCode");
            }

            var first = new GeoJsonMultiPointCoordinates<GeoJson2DGeographicCoordinates>(new[] { Position(0, 0) });
            var second = new GeoJsonMultiPointCoordinates<GeoJson2DGeographicCoordinates>(new[] { Position(0, 0) });
            first.Equals(second).Should().BeFalse("composite coordinate types use reference equality");
        }

        // ---- bounding box ----

        [Fact]
        public void GeoJsonBoundingBox_should_guard_min_and_max()
        {
            // Min/Max and the constructor parameters are typed as the bare TCoordinates (see OpenConstructor's comment).
            var type = typeof(GeoJsonBoundingBox<>);
            Method(type, nameof(object.Equals), typeof(object)).DeclaringType.Should().Be(typeof(object), "GeoJsonBoundingBox does not override Equals");

            var exception = Record.Exception(() => new GeoJsonBoundingBox<GeoJson2DGeographicCoordinates>(null, Position(1, 1)));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("min");
            exception = Record.Exception(() => new GeoJsonBoundingBox<GeoJson2DGeographicCoordinates>(Position(0, 0), null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("max");

            var min = Position(0, 0);
            var max = Position(1, 1);
            var boundingBox = new GeoJsonBoundingBox<GeoJson2DGeographicCoordinates>(min, max);
            boundingBox.Min.Should().BeSameAs(min);
            boundingBox.Max.Should().BeSameAs(max);
            boundingBox.Equals(null).Should().BeFalse();
            boundingBox.Equals(new GeoJsonBoundingBox<GeoJson2DGeographicCoordinates>(min, max)).Should().BeFalse("GeoJsonBoundingBox uses reference equality");
        }

        // ---- coordinate reference systems ----

        [Fact]
        public void GeoJsonCoordinateReferenceSystem_Type_should_be_non_null()
        {
            Property(typeof(GeoJsonCoordinateReferenceSystem), nameof(GeoJsonCoordinateReferenceSystem.Type)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(GeoJsonLinkedCoordinateReferenceSystem), nameof(GeoJsonCoordinateReferenceSystem.Type)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(GeoJsonNamedCoordinateReferenceSystem), nameof(GeoJsonCoordinateReferenceSystem.Type)).ReadState.Should().Be(NullabilityState.NotNull);

            new GeoJsonLinkedCoordinateReferenceSystem("http://example.com/crs").Type.Should().Be("link");
            new GeoJsonNamedCoordinateReferenceSystem("urn:ogc:def:crs:OGC:1.3:CRS84").Type.Should().Be("name");
        }

        [Fact]
        public void GeoJsonLinkedCoordinateReferenceSystem_should_have_non_null_href_and_nullable_href_type()
        {
            var type = typeof(GeoJsonLinkedCoordinateReferenceSystem);
            Param(Constructor(type, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var withHRefType = Constructor(type, typeof(string), typeof(string));
            Param(withHRefType, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(withHRefType, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(GeoJsonLinkedCoordinateReferenceSystem.HRef)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(GeoJsonLinkedCoordinateReferenceSystem.HRefType)).ReadState.Should().Be(NullabilityState.Nullable);

            var crs = new GeoJsonLinkedCoordinateReferenceSystem("http://example.com/crs");
            crs.HRef.Should().Be("http://example.com/crs");
            crs.HRefType.Should().BeNull();
            crs = new GeoJsonLinkedCoordinateReferenceSystem("http://example.com/crs", null);
            crs.HRefType.Should().BeNull();
            crs = new GeoJsonLinkedCoordinateReferenceSystem("http://example.com/crs", "proj4");
            crs.HRefType.Should().Be("proj4");
            crs.Equals(null).Should().BeFalse();
            crs.Equals(new GeoJsonLinkedCoordinateReferenceSystem("http://example.com/crs", "proj4")).Should().BeFalse("reference equality");

            // href is not guarded (unchanged): a null is stored as is.
            new GeoJsonLinkedCoordinateReferenceSystem(null).HRef.Should().BeNull();
        }

        [Fact]
        public void GeoJsonNamedCoordinateReferenceSystem_should_have_non_null_name()
        {
            var type = typeof(GeoJsonNamedCoordinateReferenceSystem);
            Param(Constructor(type, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(GeoJsonNamedCoordinateReferenceSystem.Name)).ReadState.Should().Be(NullabilityState.NotNull);

            var crs = new GeoJsonNamedCoordinateReferenceSystem("urn:ogc:def:crs:OGC:1.3:CRS84");
            crs.Name.Should().Be("urn:ogc:def:crs:OGC:1.3:CRS84");
            crs.Equals(null).Should().BeFalse();

            // name is not guarded (unchanged): a null is stored as is.
            new GeoJsonNamedCoordinateReferenceSystem(null).Name.Should().BeNull();
        }

        [Fact]
        public void Coordinate_reference_systems_should_round_trip_an_absent_href_type()
        {
            var linked = new GeoJsonPoint<GeoJson2DGeographicCoordinates>(
                new GeoJsonObjectArgs<GeoJson2DGeographicCoordinates> { CoordinateReferenceSystem = new GeoJsonLinkedCoordinateReferenceSystem("http://example.com/crs") },
                Position(1, 2));
            var json = linked.ToJson();
            json.Should().Be("{ \"type\" : \"Point\", \"crs\" : { \"type\" : \"link\", \"properties\" : { \"href\" : \"http://example.com/crs\" } }, \"coordinates\" : [1.0, 2.0] }");
            var rehydrated = (GeoJsonLinkedCoordinateReferenceSystem)BsonSerializer.Deserialize<GeoJsonPoint<GeoJson2DGeographicCoordinates>>(json).CoordinateReferenceSystem;
            rehydrated.HRef.Should().Be("http://example.com/crs");
            rehydrated.HRefType.Should().BeNull();

            var named = new GeoJsonPoint<GeoJson2DGeographicCoordinates>(
                new GeoJsonObjectArgs<GeoJson2DGeographicCoordinates> { CoordinateReferenceSystem = new GeoJsonNamedCoordinateReferenceSystem("EPSG:4326") },
                Position(1, 2));
            json = named.ToJson();
            json.Should().Be("{ \"type\" : \"Point\", \"crs\" : { \"type\" : \"name\", \"properties\" : { \"name\" : \"EPSG:4326\" } }, \"coordinates\" : [1.0, 2.0] }");
            ((GeoJsonNamedCoordinateReferenceSystem)BsonSerializer.Deserialize<GeoJsonPoint<GeoJson2DGeographicCoordinates>>(json).CoordinateReferenceSystem).Name.Should().Be("EPSG:4326");
        }

        // ---- args carriers ----

        [Fact]
        public void GeoJsonObjectArgs_members_should_be_nullable()
        {
            var type = typeof(GeoJsonObjectArgs<>);
            foreach (var name in new[] { "BoundingBox", "CoordinateReferenceSystem", "ExtraMembers" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, name);
                Property(type, name).WriteState.Should().Be(NullabilityState.Nullable, name);
            }

            var args = new GeoJsonObjectArgs<GeoJson2DGeographicCoordinates>();
            args.BoundingBox.Should().BeNull();
            args.CoordinateReferenceSystem.Should().BeNull();
            args.ExtraMembers.Should().BeNull();

            var boundingBox = new GeoJsonBoundingBox<GeoJson2DGeographicCoordinates>(Position(0, 0), Position(1, 1));
            var crs = new GeoJsonNamedCoordinateReferenceSystem("EPSG:4326");
            var extraMembers = new BsonDocument("x", 1);
            args.BoundingBox = boundingBox;
            args.CoordinateReferenceSystem = crs;
            args.ExtraMembers = extraMembers;
            args.BoundingBox.Should().BeSameAs(boundingBox);
            args.CoordinateReferenceSystem.Should().BeSameAs(crs);
            args.ExtraMembers.Should().BeSameAs(extraMembers);

            args.BoundingBox = null;
            args.CoordinateReferenceSystem = null;
            args.ExtraMembers = null;
            args.BoundingBox.Should().BeNull();
            args.CoordinateReferenceSystem.Should().BeNull();
            args.ExtraMembers.Should().BeNull();
        }

        [Fact]
        public void GeoJsonFeatureArgs_members_should_be_nullable()
        {
            var type = typeof(GeoJsonFeatureArgs<>);
            foreach (var name in new[] { "Id", "Properties", "BoundingBox", "CoordinateReferenceSystem", "ExtraMembers" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, name);
                Property(type, name).WriteState.Should().Be(NullabilityState.Nullable, name);
            }

            var args = new GeoJsonFeatureArgs<GeoJson2DGeographicCoordinates>();
            args.Id.Should().BeNull();
            args.Properties.Should().BeNull();

            var properties = new BsonDocument("name", "x");
            args.Id = 1;
            args.Properties = properties;
            args.Id.Should().Be(new BsonInt32(1));
            args.Properties.Should().BeSameAs(properties);

            var feature = new GeoJsonFeature<GeoJson2DGeographicCoordinates>(args, new GeoJsonPoint<GeoJson2DGeographicCoordinates>(Position(1, 2)));
            feature.Id.Should().Be(new BsonInt32(1));
            feature.Properties.Should().BeSameAs(properties);
            feature.BoundingBox.Should().BeNull();
            feature.CoordinateReferenceSystem.Should().BeNull();
            feature.ExtraMembers.Should().BeNull();
        }

        // ---- object and geometry bases ----

        [Fact]
        public void GeoJsonObject_optional_members_and_args_should_be_nullable()
        {
            var type = typeof(GeoJsonObject<>);
            var ctor = type.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.Nullable, "a null args is tolerated");
            foreach (var name in new[] { "BoundingBox", "CoordinateReferenceSystem", "ExtraMembers" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }
            Method(type, nameof(object.Equals), typeof(object)).DeclaringType.Should().Be(typeof(object), "GeoJsonObject does not override Equals");
            Method(type, nameof(object.GetHashCode), Type.EmptyTypes).DeclaringType.Should().Be(typeof(object), "GeoJsonObject does not override GetHashCode");
            Method(type, nameof(object.ToString), Type.EmptyTypes).DeclaringType.Should().Be(typeof(object), "GeoJsonObject does not override ToString");

            var withoutArgs = new GeoJsonPoint<GeoJson2DGeographicCoordinates>(Position(1, 2));
            withoutArgs.Type.Should().Be(GeoJsonObjectType.Point);
            withoutArgs.BoundingBox.Should().BeNull();
            withoutArgs.CoordinateReferenceSystem.Should().BeNull();
            withoutArgs.ExtraMembers.Should().BeNull();
            withoutArgs.Equals(null).Should().BeFalse();
            withoutArgs.Equals(new GeoJsonPoint<GeoJson2DGeographicCoordinates>(Position(1, 2))).Should().BeFalse("reference equality");
            withoutArgs.GetHashCode().Should().Be(withoutArgs.GetHashCode());
            withoutArgs.ToString().Should().Be(withoutArgs.GetType().ToString());
            withoutArgs.ToJson().Should().Be("{ \"type\" : \"Point\", \"coordinates\" : [1.0, 2.0] }");

            var withNullArgs = new GeoJsonPoint<GeoJson2DGeographicCoordinates>(null, Position(1, 2));
            withNullArgs.BoundingBox.Should().BeNull();
            withNullArgs.CoordinateReferenceSystem.Should().BeNull();
            withNullArgs.ExtraMembers.Should().BeNull();

            var withEmptyArgs = new GeoJsonPoint<GeoJson2DGeographicCoordinates>(new GeoJsonObjectArgs<GeoJson2DGeographicCoordinates>(), Position(1, 2));
            withEmptyArgs.BoundingBox.Should().BeNull();
            withEmptyArgs.CoordinateReferenceSystem.Should().BeNull();
            withEmptyArgs.ExtraMembers.Should().BeNull();
            withEmptyArgs.ToJson().Should().Be(withoutArgs.ToJson());

            var boundingBox = new GeoJsonBoundingBox<GeoJson2DGeographicCoordinates>(Position(0, 0), Position(1, 1));
            var crs = new GeoJsonNamedCoordinateReferenceSystem("EPSG:4326");
            var extraMembers = new BsonDocument("x", 1);
            var withArgs = new GeoJsonPoint<GeoJson2DGeographicCoordinates>(
                new GeoJsonObjectArgs<GeoJson2DGeographicCoordinates> { BoundingBox = boundingBox, CoordinateReferenceSystem = crs, ExtraMembers = extraMembers },
                Position(1, 2));
            withArgs.BoundingBox.Should().BeSameAs(boundingBox);
            withArgs.CoordinateReferenceSystem.Should().BeSameAs(crs);
            withArgs.ExtraMembers.Should().BeSameAs(extraMembers);
            withArgs.GetHashCode().Should().Be(withArgs.GetHashCode());
            withArgs.ToString().Should().Be(withArgs.GetType().ToString());
            withArgs.ToJson().Should().Be("{ \"type\" : \"Point\", \"crs\" : { \"type\" : \"name\", \"properties\" : { \"name\" : \"EPSG:4326\" } }, \"bbox\" : [0.0, 0.0, 1.0, 1.0], \"coordinates\" : [1.0, 2.0], \"x\" : 1 }");
        }

        [Fact]
        public void GeoJsonGeometry_args_should_be_nullable()
        {
            var ctor = typeof(GeoJsonGeometry<>).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.Nullable, "a null args is passed to the GeoJsonObject constructor, which tolerates it");

            GeoJsonGeometry<GeoJson2DGeographicCoordinates> geometry = new GeoJsonPoint<GeoJson2DGeographicCoordinates>(null, Position(1, 2));
            geometry.BoundingBox.Should().BeNull();
            geometry.CoordinateReferenceSystem.Should().BeNull();
            geometry.ExtraMembers.Should().BeNull();
        }

        // ---- geometries ----

        public static IEnumerable<object[]> GeometryTypes()
        {
            // The point's coordinates are typed as the bare TCoordinates (see OpenConstructor's comment), so its
            // constructor parameter and Coordinates property are not state-checked.
            yield return new object[] { typeof(GeoJsonPoint<>), "Coordinates", true };
            yield return new object[] { typeof(GeoJsonLineString<>), "Coordinates", false };
            yield return new object[] { typeof(GeoJsonPolygon<>), "Coordinates", false };
            yield return new object[] { typeof(GeoJsonMultiPoint<>), "Coordinates", false };
            yield return new object[] { typeof(GeoJsonMultiLineString<>), "Coordinates", false };
            yield return new object[] { typeof(GeoJsonMultiPolygon<>), "Coordinates", false };
            yield return new object[] { typeof(GeoJsonGeometryCollection<>), "Geometries", false };
        }

        [Theory]
        [MemberData(nameof(GeometryTypes))]
        public void Geometry_constructors_should_accept_null_args_and_require_coordinates(Type type, string coordinatesProperty, bool bareCoordinates)
        {
            var withoutArgs = OpenConstructor(type, 1);
            var withArgs = OpenConstructor(type, 2);
            Param(withArgs, 0).WriteState.Should().Be(NullabilityState.Nullable, $"{type.Name}(args, ...): a null args is tolerated");
            if (!bareCoordinates)
            {
                Param(withoutArgs, 0).WriteState.Should().Be(NullabilityState.NotNull, $"{type.Name}(...) guards its argument");
                Param(withArgs, 1).WriteState.Should().Be(NullabilityState.NotNull, $"{type.Name}(args, ...) guards its second argument");
                Property(type, coordinatesProperty).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{coordinatesProperty}");
            }
            Method(type, nameof(object.Equals), typeof(object)).DeclaringType.Should().Be(typeof(object), $"{type.Name} does not override Equals");
        }

        [Fact]
        public void Geometries_should_guard_coordinates_and_tolerate_null_args()
        {
            var position = Position(1, 2);
            var lineStringCoordinates = new GeoJsonLineStringCoordinates<GeoJson2DGeographicCoordinates>(new[] { Position(0, 0), Position(1, 1) });
            var polygonCoordinates = new GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>(Ring());
            var multiPointCoordinates = new GeoJsonMultiPointCoordinates<GeoJson2DGeographicCoordinates>(new[] { position });
            var multiLineStringCoordinates = new GeoJsonMultiLineStringCoordinates<GeoJson2DGeographicCoordinates>(new[] { lineStringCoordinates });
            var multiPolygonCoordinates = new GeoJsonMultiPolygonCoordinates<GeoJson2DGeographicCoordinates>(new[] { polygonCoordinates });

            AssertThrowsArgumentNull("coordinates", () => new GeoJsonPoint<GeoJson2DGeographicCoordinates>(null));
            AssertThrowsArgumentNull("coordinates", () => new GeoJsonPoint<GeoJson2DGeographicCoordinates>(null, null));
            AssertThrowsArgumentNull("coordinates", () => new GeoJsonLineString<GeoJson2DGeographicCoordinates>(null));
            AssertThrowsArgumentNull("coordinates", () => new GeoJsonLineString<GeoJson2DGeographicCoordinates>(null, null));
            AssertThrowsArgumentNull("coordinates", () => new GeoJsonPolygon<GeoJson2DGeographicCoordinates>(null));
            AssertThrowsArgumentNull("coordinates", () => new GeoJsonPolygon<GeoJson2DGeographicCoordinates>(null, null));
            AssertThrowsArgumentNull("coordinates", () => new GeoJsonMultiPoint<GeoJson2DGeographicCoordinates>(null));
            AssertThrowsArgumentNull("coordinates", () => new GeoJsonMultiPoint<GeoJson2DGeographicCoordinates>(null, null));
            AssertThrowsArgumentNull("coordinates", () => new GeoJsonMultiLineString<GeoJson2DGeographicCoordinates>(null));
            AssertThrowsArgumentNull("coordinates", () => new GeoJsonMultiLineString<GeoJson2DGeographicCoordinates>(null, null));
            AssertThrowsArgumentNull("coordinates", () => new GeoJsonMultiPolygon<GeoJson2DGeographicCoordinates>(null));
            AssertThrowsArgumentNull("coordinates", () => new GeoJsonMultiPolygon<GeoJson2DGeographicCoordinates>(null, null));

            new GeoJsonPoint<GeoJson2DGeographicCoordinates>(null, position).Coordinates.Should().BeSameAs(position);
            new GeoJsonLineString<GeoJson2DGeographicCoordinates>(null, lineStringCoordinates).Coordinates.Should().BeSameAs(lineStringCoordinates);
            new GeoJsonPolygon<GeoJson2DGeographicCoordinates>(null, polygonCoordinates).Coordinates.Should().BeSameAs(polygonCoordinates);
            new GeoJsonMultiPoint<GeoJson2DGeographicCoordinates>(null, multiPointCoordinates).Coordinates.Should().BeSameAs(multiPointCoordinates);
            new GeoJsonMultiLineString<GeoJson2DGeographicCoordinates>(null, multiLineStringCoordinates).Coordinates.Should().BeSameAs(multiLineStringCoordinates);
            new GeoJsonMultiPolygon<GeoJson2DGeographicCoordinates>(null, multiPolygonCoordinates).Coordinates.Should().BeSameAs(multiPolygonCoordinates);

            var point = new GeoJsonPoint<GeoJson2DGeographicCoordinates>(position);
            point.Coordinates.Should().BeSameAs(position);
            point.Equals(null).Should().BeFalse();
            point.Equals(new GeoJsonPoint<GeoJson2DGeographicCoordinates>(position)).Should().BeFalse("geometries use reference equality");
        }

        [Fact]
        public void GeoJsonGeometryCollection_should_guard_geometries()
        {
            var type = typeof(GeoJsonGeometryCollection<>);
            Param(OpenConstructor(type, 1), 0).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull, "a null geometry is rejected");
            Param(OpenConstructor(type, 2), 1).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull, "a null geometry is rejected");
            Property(type, "Geometries").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            AssertThrowsArgumentNull("geometries", () => new GeoJsonGeometryCollection<GeoJson2DGeographicCoordinates>(null));
            AssertThrowsArgumentNull("geometries", () => new GeoJsonGeometryCollection<GeoJson2DGeographicCoordinates>(null, null));
            var exception = Record.Exception(() => new GeoJsonGeometryCollection<GeoJson2DGeographicCoordinates>(new GeoJsonGeometry<GeoJson2DGeographicCoordinates>[] { null }));
            exception.Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("geometries");

            var point = new GeoJsonPoint<GeoJson2DGeographicCoordinates>(Position(1, 2));
            var collection = new GeoJsonGeometryCollection<GeoJson2DGeographicCoordinates>(null, new[] { point });
            collection.Geometries.Should().Equal(point);
            collection.Type.Should().Be(GeoJsonObjectType.GeometryCollection);
            collection.ToJson().Should().Be("{ \"type\" : \"GeometryCollection\", \"geometries\" : [{ \"type\" : \"Point\", \"coordinates\" : [1.0, 2.0] }] }");
        }

        // ---- features ----

        [Fact]
        public void GeoJsonFeature_geometry_id_and_properties_should_be_nullable()
        {
            var type = typeof(GeoJsonFeature<>);
            Param(OpenConstructor(type, 1), 0).WriteState.Should().Be(NullabilityState.Nullable, "a feature may have no geometry (RFC 7946)");
            var withArgs = OpenConstructor(type, 2);
            Param(withArgs, 0).WriteState.Should().Be(NullabilityState.Nullable, "a null args is tolerated");
            Param(withArgs, 1).WriteState.Should().Be(NullabilityState.Nullable, "a feature may have no geometry (RFC 7946)");
            foreach (var name in new[] { "Geometry", "Id", "Properties" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }
            Method(type, nameof(object.Equals), typeof(object)).DeclaringType.Should().Be(typeof(object), "GeoJsonFeature does not override Equals");

            var withoutGeometry = new GeoJsonFeature<GeoJson2DGeographicCoordinates>((GeoJsonGeometry<GeoJson2DGeographicCoordinates>)null);
            withoutGeometry.Geometry.Should().BeNull();
            withoutGeometry.Id.Should().BeNull();
            withoutGeometry.Properties.Should().BeNull();
            withoutGeometry.Type.Should().Be(GeoJsonObjectType.Feature);
            new GeoJsonFeature<GeoJson2DGeographicCoordinates>(null, null).Geometry.Should().BeNull();

            var point = new GeoJsonPoint<GeoJson2DGeographicCoordinates>(Position(1, 2));
            var withGeometry = new GeoJsonFeature<GeoJson2DGeographicCoordinates>(null, point);
            withGeometry.Geometry.Should().BeSameAs(point);
            withGeometry.Id.Should().BeNull();
            withGeometry.Properties.Should().BeNull();

            withoutGeometry.Equals(null).Should().BeFalse();
            withoutGeometry.Equals(withoutGeometry).Should().BeTrue();
            withoutGeometry.Equals(new GeoJsonFeature<GeoJson2DGeographicCoordinates>((GeoJsonGeometry<GeoJson2DGeographicCoordinates>)null)).Should().BeFalse("features use reference equality");
            withoutGeometry.Equals(withGeometry).Should().BeFalse();
            withGeometry.Equals(withoutGeometry).Should().BeFalse();
            withGeometry.Equals(new GeoJsonFeature<GeoJson2DGeographicCoordinates>(point)).Should().BeFalse("features use reference equality");
        }

        [Fact]
        public void GeoJsonFeature_should_round_trip_a_null_geometry_and_absent_id_and_properties()
        {
            var withoutGeometry = new GeoJsonFeature<GeoJson2DGeographicCoordinates>((GeoJsonGeometry<GeoJson2DGeographicCoordinates>)null);
            var json = withoutGeometry.ToJson();
            json.Should().Be("{ \"type\" : \"Feature\", \"geometry\" : null }");
            var rehydrated = BsonSerializer.Deserialize<GeoJsonFeature<GeoJson2DGeographicCoordinates>>(json);
            rehydrated.Geometry.Should().BeNull();
            rehydrated.Id.Should().BeNull();
            rehydrated.Properties.Should().BeNull();

            var withEverything = new GeoJsonFeature<GeoJson2DGeographicCoordinates>(
                new GeoJsonFeatureArgs<GeoJson2DGeographicCoordinates> { Id = 1, Properties = new BsonDocument("name", "x") },
                new GeoJsonPoint<GeoJson2DGeographicCoordinates>(Position(1, 2)));
            json = withEverything.ToJson();
            json.Should().Be("{ \"type\" : \"Feature\", \"geometry\" : { \"type\" : \"Point\", \"coordinates\" : [1.0, 2.0] }, \"id\" : 1, \"properties\" : { \"name\" : \"x\" } }");
            rehydrated = BsonSerializer.Deserialize<GeoJsonFeature<GeoJson2DGeographicCoordinates>>(json);
            rehydrated.Geometry.Should().BeOfType<GeoJsonPoint<GeoJson2DGeographicCoordinates>>().Which.Coordinates.Should().Be(Position(1, 2));
            rehydrated.Id.Should().Be(new BsonInt32(1));
            rehydrated.Properties.Should().Be(new BsonDocument("name", "x"));
            rehydrated.ToJson().Should().Be(json);
        }

        [Fact]
        public void GeoJsonFeatureCollection_should_guard_features()
        {
            var type = typeof(GeoJsonFeatureCollection<>);
            var withoutArgs = OpenConstructor(type, 1);
            Param(withoutArgs, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(withoutArgs, 0).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull, "a null feature is rejected");
            var withArgs = OpenConstructor(type, 2);
            Param(withArgs, 0).WriteState.Should().Be(NullabilityState.Nullable, "a null args is tolerated");
            Param(withArgs, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(withArgs, 1).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull, "a null feature is rejected");
            Property(type, "Features").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "Features").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            AssertThrowsArgumentNull("features", () => new GeoJsonFeatureCollection<GeoJson2DGeographicCoordinates>(null));
            AssertThrowsArgumentNull("features", () => new GeoJsonFeatureCollection<GeoJson2DGeographicCoordinates>(null, null));
            var exception = Record.Exception(() => new GeoJsonFeatureCollection<GeoJson2DGeographicCoordinates>(new GeoJsonFeature<GeoJson2DGeographicCoordinates>[] { null }));
            exception.Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("features");

            var feature = new GeoJsonFeature<GeoJson2DGeographicCoordinates>((GeoJsonGeometry<GeoJson2DGeographicCoordinates>)null);
            var collection = new GeoJsonFeatureCollection<GeoJson2DGeographicCoordinates>(null, new[] { feature });
            collection.Features.Should().Equal(feature);
            collection.Type.Should().Be(GeoJsonObjectType.FeatureCollection);
            collection.ToJson().Should().Be("{ \"type\" : \"FeatureCollection\", \"features\" : [{ \"type\" : \"Feature\", \"geometry\" : null }] }");
        }

        // ---- GeoJson static factory ----

        [Fact]
        public void GeoJson_factory_should_return_non_null_and_accept_null_only_for_args_and_geometry()
        {
            var methods = typeof(GeoJson).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.DeclaringType == typeof(GeoJson)).ToList();
            methods.Should().HaveCount(31);
            foreach (var method in methods)
            {
                var signature = $"{method.Name}({string.Join(", ", method.GetParameters().Select(p => p.Name))})";
                Return(method).ReadState.Should().Be(NullabilityState.NotNull, signature);
                foreach (var parameter in method.GetParameters())
                {
                    if (parameter.ParameterType.IsValueType || parameter.ParameterType.IsGenericParameter)
                    {
                        continue; // doubles, and the bare TCoordinates (see OpenConstructor's comment)
                    }

                    var info = __context.Create(parameter);
                    var expected = parameter.Name is "args" or "geometry" ? NullabilityState.Nullable : NullabilityState.NotNull;
                    info.WriteState.Should().Be(expected, $"{signature}: {parameter.Name}");
                    if (parameter.ParameterType.IsArray && !parameter.ParameterType.GetElementType().IsGenericParameter)
                    {
                        info.ElementType.WriteState.Should().Be(NullabilityState.NotNull, $"{signature}: {parameter.Name} elements");
                    }
                }
            }
        }

        [Fact]
        public void GeoJson_factory_should_build_every_type()
        {
            // A literal null args next to a params array is ambiguous with the params-only overload (CS0121, unchanged), so a typed null is used.
            GeoJsonObjectArgs<GeoJson2DGeographicCoordinates> noArgs = null;
            var ring = RingPositions();
            var point = GeoJson.Point(GeoJson.Geographic(1, 2));
            point.Coordinates.Should().Be(Position(1, 2));
            GeoJson.Point(null, GeoJson.Geographic(1, 2)).BoundingBox.Should().BeNull();
            GeoJson.Point(GeoJson.Position(1, 2)).Coordinates.Should().Be(new GeoJson2DCoordinates(1, 2));
            GeoJson.Point(GeoJson.Position(1, 2, 3)).Coordinates.Should().Be(new GeoJson3DCoordinates(1, 2, 3));
            GeoJson.Point(GeoJson.Projected(1, 2)).Coordinates.Should().Be(new GeoJson2DProjectedCoordinates(1, 2));
            GeoJson.Point(GeoJson.Projected(1, 2, 3)).Coordinates.Should().Be(new GeoJson3DProjectedCoordinates(1, 2, 3));
            GeoJson.Point(GeoJson.Geographic(1, 2, 3)).Coordinates.Should().Be(new GeoJson3DGeographicCoordinates(1, 2, 3));

            var boundingBox = GeoJson.BoundingBox(Position(0, 0), Position(1, 1));
            boundingBox.Min.Should().Be(Position(0, 0));
            GeoJson.LineString(Position(0, 0), Position(1, 1)).Coordinates.Positions.Should().HaveCount(2);
            GeoJson.LineString(noArgs, Position(0, 0), Position(1, 1)).Coordinates.Positions.Should().HaveCount(2);
            GeoJson.LineStringCoordinates(Position(0, 0), Position(1, 1)).Positions.Should().HaveCount(2);
            GeoJson.LinearRingCoordinates(ring).Positions.Should().HaveCount(4);
            GeoJson.Polygon(ring).Coordinates.Exterior.Positions.Should().HaveCount(4);
            GeoJson.Polygon(null, ring).Coordinates.Exterior.Positions.Should().HaveCount(4);
            var polygonCoordinates = GeoJson.PolygonCoordinates(ring);
            GeoJson.Polygon(polygonCoordinates).Coordinates.Should().BeSameAs(polygonCoordinates);
            GeoJson.Polygon(null, polygonCoordinates).Coordinates.Should().BeSameAs(polygonCoordinates);
            GeoJson.PolygonCoordinates(GeoJson.LinearRingCoordinates(ring), GeoJson.LinearRingCoordinates(ring)).Holes.Should().HaveCount(1);
            GeoJson.MultiPoint(Position(0, 0)).Coordinates.Positions.Should().HaveCount(1);
            GeoJson.MultiPoint(noArgs, Position(0, 0)).Coordinates.Positions.Should().HaveCount(1);
            var lineStringCoordinates = GeoJson.LineStringCoordinates(Position(0, 0), Position(1, 1));
            GeoJson.MultiLineString(lineStringCoordinates).Coordinates.LineStrings.Should().Equal(lineStringCoordinates);
            GeoJson.MultiLineString(noArgs, lineStringCoordinates).Coordinates.LineStrings.Should().Equal(lineStringCoordinates);
            GeoJson.MultiPolygon(polygonCoordinates).Coordinates.Polygons.Should().Equal(polygonCoordinates);
            GeoJson.MultiPolygon(noArgs, polygonCoordinates).Coordinates.Polygons.Should().Equal(polygonCoordinates);
            GeoJson.GeometryCollection<GeoJson2DGeographicCoordinates>(point).Geometries.Should().Equal(point);
            GeoJson.GeometryCollection(noArgs, point).Geometries.Should().Equal(point);
            var feature = GeoJson.Feature(point);
            feature.Geometry.Should().BeSameAs(point);
            GeoJson.Feature<GeoJson2DGeographicCoordinates>(null).Geometry.Should().BeNull();
            GeoJson.Feature<GeoJson2DGeographicCoordinates>(null, null).Geometry.Should().BeNull();
            GeoJson.FeatureCollection(feature).Features.Should().Equal(feature);
            GeoJson.FeatureCollection(noArgs, feature).Features.Should().Equal(feature);
        }

        [Fact]
        public void GeoJson_factory_should_guard_params_arrays()
        {
            AssertThrowsArgumentNull("positions", () => GeoJson.LineString((GeoJson2DGeographicCoordinates[])null));
            AssertThrowsArgumentNull("positions", () => GeoJson.LineString(null, (GeoJson2DGeographicCoordinates[])null));
            AssertThrowsArgumentNull("positions", () => GeoJson.LineStringCoordinates((GeoJson2DGeographicCoordinates[])null));
            AssertThrowsArgumentNull("positions", () => GeoJson.LinearRingCoordinates((GeoJson2DGeographicCoordinates[])null));
            AssertThrowsArgumentNull("positions", () => GeoJson.MultiPoint((GeoJson2DGeographicCoordinates[])null));
            AssertThrowsArgumentNull("positions", () => GeoJson.MultiPoint(null, (GeoJson2DGeographicCoordinates[])null));
            AssertThrowsArgumentNull("positions", () => GeoJson.Polygon((GeoJson2DGeographicCoordinates[])null));
            AssertThrowsArgumentNull("positions", () => GeoJson.Polygon(null, (GeoJson2DGeographicCoordinates[])null));
            AssertThrowsArgumentNull("positions", () => GeoJson.PolygonCoordinates((GeoJson2DGeographicCoordinates[])null));
            AssertThrowsArgumentNull("holes", () => GeoJson.PolygonCoordinates(Ring(), null));
            AssertThrowsArgumentNull("exterior", () => GeoJson.PolygonCoordinates(null, Array.Empty<GeoJsonLinearRingCoordinates<GeoJson2DGeographicCoordinates>>()));
            AssertThrowsArgumentNull("lineStrings", () => GeoJson.MultiLineString((GeoJsonLineStringCoordinates<GeoJson2DGeographicCoordinates>[])null));
            AssertThrowsArgumentNull("lineStrings", () => GeoJson.MultiLineString(null, (GeoJsonLineStringCoordinates<GeoJson2DGeographicCoordinates>[])null));
            AssertThrowsArgumentNull("polygons", () => GeoJson.MultiPolygon((GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>[])null));
            AssertThrowsArgumentNull("polygons", () => GeoJson.MultiPolygon(null, (GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>[])null));
            AssertThrowsArgumentNull("geometries", () => GeoJson.GeometryCollection((GeoJsonGeometry<GeoJson2DGeographicCoordinates>[])null));
            AssertThrowsArgumentNull("geometries", () => GeoJson.GeometryCollection(null, (GeoJsonGeometry<GeoJson2DGeographicCoordinates>[])null));
            AssertThrowsArgumentNull("features", () => GeoJson.FeatureCollection((GeoJsonFeature<GeoJson2DGeographicCoordinates>[])null));
            AssertThrowsArgumentNull("features", () => GeoJson.FeatureCollection(null, (GeoJsonFeature<GeoJson2DGeographicCoordinates>[])null));
            AssertThrowsArgumentNull("coordinates", () => GeoJson.Point((GeoJson2DGeographicCoordinates)null));
            AssertThrowsArgumentNull("coordinates", () => GeoJson.Polygon((GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>)null));
            AssertThrowsArgumentNull("min", () => GeoJson.BoundingBox(null, Position(1, 1)));
            AssertThrowsArgumentNull("max", () => GeoJson.BoundingBox(Position(0, 0), null));

            var exception = Record.Exception(() => GeoJson.Polygon(Position(0, 0), null, Position(1, 1), Position(0, 0)));
            exception.Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("positions");
        }

        private static void AssertThrowsArgumentNull(string paramName, Action action)
        {
            var exception = Record.Exception(action);
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be(paramName);
        }

        // ---- coordinate, bounding-box and CRS serializers ----

        // Reads one flag of the compiler-emitted NullableAttribute on a type (position 0 is the base type itself,
        // position 1 its first type argument), falling back to NullableContextAttribute (0 = oblivious).
        private static byte BaseTypeFlag(Type type, int position)
        {
            var attribute = type.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute");
            if (attribute != null)
            {
                var argument = attribute.ConstructorArguments[0];
                return argument.Value is byte b
                    ? b
                    : (byte)((IReadOnlyCollection<CustomAttributeTypedArgument>)argument.Value).ElementAt(position).Value;
            }

            for (var current = type; current != null; current = current.DeclaringType)
            {
                var context = current.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableContextAttribute");
                if (context != null)
                {
                    return (byte)context.ConstructorArguments[0].Value;
                }
            }

            return 0;
        }

        // Every T4 serializer derives from ClassSerializerBase<TValue>; generic serializers are closed over
        // GeoJson2DGeographicCoordinates (the base-type flag is read on the open definition).
        public static IEnumerable<object[]> CoordinateBoundingBoxAndCrsSerializerTypes() => new[]
        {
            new object[] { typeof(GeoJsonCoordinatesSerializer), typeof(GeoJsonCoordinates) },
            new object[] { typeof(GeoJson2DCoordinatesSerializer), typeof(GeoJson2DCoordinates) },
            new object[] { typeof(GeoJson2DGeographicCoordinatesSerializer), typeof(GeoJson2DGeographicCoordinates) },
            new object[] { typeof(GeoJson2DProjectedCoordinatesSerializer), typeof(GeoJson2DProjectedCoordinates) },
            new object[] { typeof(GeoJson3DCoordinatesSerializer), typeof(GeoJson3DCoordinates) },
            new object[] { typeof(GeoJson3DGeographicCoordinatesSerializer), typeof(GeoJson3DGeographicCoordinates) },
            new object[] { typeof(GeoJson3DProjectedCoordinatesSerializer), typeof(GeoJson3DProjectedCoordinates) },
            new object[] { typeof(GeoJsonLinearRingCoordinatesSerializer<GeoJson2DGeographicCoordinates>), typeof(GeoJsonLinearRingCoordinates<GeoJson2DGeographicCoordinates>) },
            new object[] { typeof(GeoJsonLineStringCoordinatesSerializer<GeoJson2DGeographicCoordinates>), typeof(GeoJsonLineStringCoordinates<GeoJson2DGeographicCoordinates>) },
            new object[] { typeof(GeoJsonMultiLineStringCoordinatesSerializer<GeoJson2DGeographicCoordinates>), typeof(GeoJsonMultiLineStringCoordinates<GeoJson2DGeographicCoordinates>) },
            new object[] { typeof(GeoJsonMultiPointCoordinatesSerializer<GeoJson2DGeographicCoordinates>), typeof(GeoJsonMultiPointCoordinates<GeoJson2DGeographicCoordinates>) },
            new object[] { typeof(GeoJsonMultiPolygonCoordinatesSerializer<GeoJson2DGeographicCoordinates>), typeof(GeoJsonMultiPolygonCoordinates<GeoJson2DGeographicCoordinates>) },
            new object[] { typeof(GeoJsonPolygonCoordinatesSerializer<GeoJson2DGeographicCoordinates>), typeof(GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>) },
            new object[] { typeof(GeoJsonBoundingBoxSerializer<GeoJson2DGeographicCoordinates>), typeof(GeoJsonBoundingBox<GeoJson2DGeographicCoordinates>) },
            new object[] { typeof(GeoJsonCoordinateReferenceSystemSerializer), typeof(GeoJsonCoordinateReferenceSystem) },
            new object[] { typeof(GeoJsonLinkedCoordinateReferenceSystemSerializer), typeof(GeoJsonLinkedCoordinateReferenceSystem) },
            new object[] { typeof(GeoJsonNamedCoordinateReferenceSystemSerializer), typeof(GeoJsonNamedCoordinateReferenceSystem) },
        };

        [Theory]
        [MemberData(nameof(CoordinateBoundingBoxAndCrsSerializerTypes))]
        public void Coordinate_bounding_box_and_crs_serializers_should_declare_a_nullable_value_type_argument(Type serializerType, Type valueType)
        {
            AssertClassSerializerWithNullableValueType(serializerType, valueType);
        }

        // Shared by the T4 (coordinate, bounding-box, CRS) and T5 (object, geometry, feature) serializer theories.
        private static void AssertClassSerializerWithNullableValueType(Type serializerType, Type valueType)
        {
            var definition = serializerType.IsGenericType ? serializerType.GetGenericTypeDefinition() : serializerType;
            definition.BaseType.GetGenericTypeDefinition().Should().Be(typeof(ClassSerializerBase<>));
            serializerType.BaseType.GenericTypeArguments.Single().Should().Be(valueType);
            // ClassSerializerBase<TValue> maps BSON null to C# null, so TValue is declared nullable (Bson 1c: StringSerializer : SealedClassSerializerBase<string?>)
            BaseTypeFlag(definition, 1).Should().Be(2, $"{definition.Name} should derive from ClassSerializerBase<{valueType.Name}?>");
            if (definition.IsGenericTypeDefinition)
            {
                BaseTypeFlag(definition, 2).Should().Be(1, "TCoordinates carries its own (non-null) nullability");
            }

            Return(Method(serializerType, "Deserialize", typeof(BsonDeserializationContext), typeof(BsonDeserializationArgs))).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Method(serializerType, "Serialize", typeof(BsonSerializationContext), typeof(BsonSerializationArgs), valueType), 2).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(serializerType, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Property(serializerType, nameof(IBsonSerializer.ValueType)).ReadState.Should().Be(NullabilityState.NotNull);

            // the protected hooks are only called with (and only return) non-null values
            var deserializeValue = Method(serializerType, "DeserializeValue", typeof(BsonDeserializationContext), typeof(BsonDeserializationArgs));
            if (deserializeValue.DeclaringType == serializerType)
            {
                Return(deserializeValue).ReadState.Should().Be(NullabilityState.NotNull);
                Param(Method(serializerType, "SerializeValue", typeof(BsonSerializationContext), typeof(BsonSerializationArgs), valueType), 2).WriteState.Should().Be(NullabilityState.NotNull);
            }

            var getActualType = Method(serializerType, "GetActualType", typeof(BsonDeserializationContext));
            if (getActualType.DeclaringType == serializerType)
            {
                Return(getActualType).ReadState.Should().Be(NullabilityState.NotNull);
            }

            // no Instance singletons; a public parameterless constructor (the registry uses it through [BsonSerializer])
            serializerType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static).Should().BeNull();
            serializerType.GetField("Instance", BindingFlags.Public | BindingFlags.Static).Should().BeNull();
            serializerType.GetConstructor(Type.EmptyTypes).Should().NotBeNull();
            foreach (var internalCtor in serializerType.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Where(c => c.IsAssembly))
            {
                Param(internalCtor, 0).WriteState.Should().Be(NullabilityState.NotNull, "the serialization domain is required");
            }

            // the registry resolves the value type to this serializer (through the [BsonSerializer] attribute)
            BsonSerializer.LookupSerializer(valueType).Should().BeOfType(serializerType);

            // behavior: BSON null <-> C# null, inherited from ClassSerializerBase
            var serializer = (IBsonSerializer)Activator.CreateInstance(serializerType);
            serializer.ValueType.Should().Be(valueType);
            var nullBytes = ToWrappedBson(serializer, null);
            nullBytes.Should().Equal(new BsonDocument("v", BsonNull.Value).ToBson());
            FromWrappedBson(serializer, nullBytes).Should().BeNull();
        }

        public static IEnumerable<object[]> CoordinateBoundingBoxAndCrsSerializerValues()
        {
            var lineString = new GeoJsonLineStringCoordinates<GeoJson2DGeographicCoordinates>(new[] { Position(0, 0), Position(1, 1) });
            var polygon = new GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>(Ring(), new[] { Ring() });
            const string ring = "[[0.0, 0.0], [1.0, 0.0], [1.0, 1.0], [0.0, 0.0]]";
            return new[]
            {
                new object[] { new GeoJson2DCoordinatesSerializer(), new GeoJson2DCoordinates(1, 2), "[1.0, 2.0]" },
                new object[] { new GeoJson2DGeographicCoordinatesSerializer(), new GeoJson2DGeographicCoordinates(1, 2), "[1.0, 2.0]" },
                new object[] { new GeoJson2DProjectedCoordinatesSerializer(), new GeoJson2DProjectedCoordinates(1, 2), "[1.0, 2.0]" },
                new object[] { new GeoJson3DCoordinatesSerializer(), new GeoJson3DCoordinates(1, 2, 3), "[1.0, 2.0, 3.0]" },
                new object[] { new GeoJson3DGeographicCoordinatesSerializer(), new GeoJson3DGeographicCoordinates(1, 2, 3), "[1.0, 2.0, 3.0]" },
                new object[] { new GeoJson3DProjectedCoordinatesSerializer(), new GeoJson3DProjectedCoordinates(1, 2, 3), "[1.0, 2.0, 3.0]" },
                new object[] { new GeoJsonLinearRingCoordinatesSerializer<GeoJson2DGeographicCoordinates>(), Ring(), ring },
                new object[] { new GeoJsonLineStringCoordinatesSerializer<GeoJson2DGeographicCoordinates>(), lineString, "[[0.0, 0.0], [1.0, 1.0]]" },
                new object[] { new GeoJsonMultiLineStringCoordinatesSerializer<GeoJson2DGeographicCoordinates>(), new GeoJsonMultiLineStringCoordinates<GeoJson2DGeographicCoordinates>(new[] { lineString, lineString }), "[[[0.0, 0.0], [1.0, 1.0]], [[0.0, 0.0], [1.0, 1.0]]]" },
                new object[] { new GeoJsonMultiPointCoordinatesSerializer<GeoJson2DGeographicCoordinates>(), new GeoJsonMultiPointCoordinates<GeoJson2DGeographicCoordinates>(new[] { Position(0, 0), Position(1, 1) }), "[[0.0, 0.0], [1.0, 1.0]]" },
                new object[] { new GeoJsonMultiPolygonCoordinatesSerializer<GeoJson2DGeographicCoordinates>(), new GeoJsonMultiPolygonCoordinates<GeoJson2DGeographicCoordinates>(new[] { polygon }), $"[[{ring}, {ring}]]" },
                new object[] { new GeoJsonPolygonCoordinatesSerializer<GeoJson2DGeographicCoordinates>(), polygon, $"[{ring}, {ring}]" },
                new object[] { new GeoJsonPolygonCoordinatesSerializer<GeoJson2DGeographicCoordinates>(), new GeoJsonPolygonCoordinates<GeoJson2DGeographicCoordinates>(Ring()), $"[{ring}]" },
                new object[] { new GeoJsonBoundingBoxSerializer<GeoJson2DGeographicCoordinates>(), new GeoJsonBoundingBox<GeoJson2DGeographicCoordinates>(Position(0, 0), Position(1, 2)), "[0.0, 0.0, 1.0, 2.0]" },
                new object[] { new GeoJsonLinkedCoordinateReferenceSystemSerializer(), new GeoJsonLinkedCoordinateReferenceSystem("http://example.com/crs", "proj4"), "{ type : 'link', properties : { href : 'http://example.com/crs', type : 'proj4' } }" },
                new object[] { new GeoJsonLinkedCoordinateReferenceSystemSerializer(), new GeoJsonLinkedCoordinateReferenceSystem("http://example.com/crs"), "{ type : 'link', properties : { href : 'http://example.com/crs' } }" },
                new object[] { new GeoJsonNamedCoordinateReferenceSystemSerializer(), new GeoJsonNamedCoordinateReferenceSystem("EPSG:4326"), "{ type : 'name', properties : { name : 'EPSG:4326' } }" },
                // the abstract dispatchers serialize through the actual type's serializer
                new object[] { new GeoJsonCoordinatesSerializer(), new GeoJson3DCoordinates(1, 2, 3), "[1.0, 2.0, 3.0]" },
                new object[] { new GeoJsonCoordinateReferenceSystemSerializer(), new GeoJsonNamedCoordinateReferenceSystem("EPSG:4326"), "{ type : 'name', properties : { name : 'EPSG:4326' } }" },
            };
        }

        [Theory]
        [MemberData(nameof(CoordinateBoundingBoxAndCrsSerializerValues))]
        public void Coordinate_bounding_box_and_crs_serializers_should_round_trip_byte_identical_BSON(IBsonSerializer serializer, object value, string expectedJson)
        {
            var expectedBytes = BsonDocument.Parse($"{{ v : {expectedJson} }}").ToBson();

            var bytes = ToWrappedBson(serializer, value);
            bytes.Should().Equal(expectedBytes);

            if (serializer is GeoJsonCoordinatesSerializer)
            {
                // unchanged: there is no way to determine the actual type of a GeoJsonCoordinates
                Record.Exception(() => FromWrappedBson(serializer, bytes)).Should().BeOfType<NotSupportedException>();
                return;
            }

            var rehydrated = FromWrappedBson(serializer, bytes);
            rehydrated.Should().BeOfType(value.GetType());
            ToWrappedBson(serializer, rehydrated).Should().Equal(expectedBytes);
        }

        [Fact]
        public void Coordinate_reference_systems_should_round_trip_through_the_registry()
        {
            foreach (var crs in new GeoJsonCoordinateReferenceSystem[]
            {
                new GeoJsonLinkedCoordinateReferenceSystem("http://example.com/crs", "proj4"),
                new GeoJsonLinkedCoordinateReferenceSystem("http://example.com/crs"),
                new GeoJsonNamedCoordinateReferenceSystem("EPSG:4326"),
            })
            {
                var document = crs.ToBsonDocument();
                var bytes = crs.ToBson();
                bytes.Should().Equal(document.ToBson());

                var fromDocument = BsonSerializer.Deserialize<GeoJsonCoordinateReferenceSystem>(document);
                var fromBytes = BsonSerializer.Deserialize<GeoJsonCoordinateReferenceSystem>(bytes);
                fromDocument.Should().BeOfType(crs.GetType());
                fromBytes.Should().BeOfType(crs.GetType());
                fromDocument.ToBsonDocument().Should().Be(document);
                fromBytes.ToBson().Should().Equal(bytes);
            }
        }

        [Fact]
        public void Coordinate_bounding_box_and_crs_serializers_should_keep_their_error_behavior()
        {
            // the CRS deserializers require "properties" and "href"/"name": the non-null HRef/Name passed to the constructors
            AssertDeserializeThrows<BsonSerializationException>(new GeoJsonLinkedCoordinateReferenceSystemSerializer(), "{ type : 'link' }", "Missing element: 'properties'.");
            AssertDeserializeThrows<BsonSerializationException>(new GeoJsonLinkedCoordinateReferenceSystemSerializer(), "{ type : 'link', properties : { type : 'proj4' } }", "Missing element: 'href'.");
            AssertDeserializeThrows<BsonSerializationException>(new GeoJsonNamedCoordinateReferenceSystemSerializer(), "{ type : 'name' }", "Missing element: 'properties'.");
            AssertDeserializeThrows<BsonSerializationException>(new GeoJsonNamedCoordinateReferenceSystemSerializer(), "{ type : 'name', properties : { } }", "Missing element: 'name'.");
            AssertDeserializeThrows<BsonSerializationException>(new GeoJsonLinkedCoordinateReferenceSystemSerializer(), "{ properties : { href : 'x' } }", "Missing element: 'type'.");
            AssertDeserializeThrows<FormatException>(new GeoJsonLinkedCoordinateReferenceSystemSerializer(), "{ type : 'name', properties : { href : 'x' } }", "Expected type to be 'link'.");
            AssertDeserializeThrows<FormatException>(new GeoJsonNamedCoordinateReferenceSystemSerializer(), "{ type : 'link', properties : { name : 'x' } }", "Expected type to be 'name'.");

            // the CRS dispatcher
            AssertDeserializeThrows<FormatException>(new GeoJsonCoordinateReferenceSystemSerializer(), "{ properties : { name : 'x' } }", "GeoJsonCoordinateReferenceSystem object is missing the type field.");
            AssertDeserializeThrows<FormatException>(new GeoJsonCoordinateReferenceSystemSerializer(), "{ type : 'other' }", "The type field of the GeoJsonCoordinateReferenceSystem is not valid: 'other'.");
            var named = FromWrappedBson(new GeoJsonCoordinateReferenceSystemSerializer(), BsonDocument.Parse("{ v : { type : 'name', properties : { name : 'x' } } }").ToBson());
            named.Should().BeOfType<GeoJsonNamedCoordinateReferenceSystem>().Which.Name.Should().Be("x");

            // the bounding box needs an even number of values
            AssertDeserializeThrows<FormatException>(new GeoJsonBoundingBoxSerializer<GeoJson2DGeographicCoordinates>(), "[0.0, 0.0, 1.0]", "Bounding box array does not have an even number of values.");

            // serializer equality (unchanged): structural on the item serializer, constant hash code
            foreach (var type in new[]
            {
                typeof(GeoJsonLinearRingCoordinatesSerializer<GeoJson2DGeographicCoordinates>),
                typeof(GeoJsonLineStringCoordinatesSerializer<GeoJson2DGeographicCoordinates>),
                typeof(GeoJsonMultiLineStringCoordinatesSerializer<GeoJson2DGeographicCoordinates>),
                typeof(GeoJsonMultiPointCoordinatesSerializer<GeoJson2DGeographicCoordinates>),
                typeof(GeoJsonMultiPolygonCoordinatesSerializer<GeoJson2DGeographicCoordinates>),
                typeof(GeoJsonPolygonCoordinatesSerializer<GeoJson2DGeographicCoordinates>),
                typeof(GeoJsonBoundingBoxSerializer<GeoJson2DGeographicCoordinates>),
            })
            {
                Method(type, "Equals", typeof(object)).DeclaringType.Should().Be(type);
                var subject = Activator.CreateInstance(type);
                subject.Equals(null).Should().BeFalse(type.Name);
                subject.Equals(subject).Should().BeTrue(type.Name);
                subject.Equals(Activator.CreateInstance(type)).Should().BeTrue(type.Name);
                subject.Equals(new GeoJson2DCoordinatesSerializer()).Should().BeFalse(type.Name);
                subject.GetHashCode().Should().Be(0, type.Name);
            }
        }

        private static void AssertDeserializeThrows<TException>(IBsonSerializer serializer, string json, string message)
            where TException : Exception
        {
            var bytes = BsonDocument.Parse($"{{ v : {json} }}").ToBson();
            var exception = Record.Exception(() => FromWrappedBson(serializer, bytes));
            exception.Should().BeOfType<TException>().Which.Message.Should().Be(message);
        }

        // Coordinates and bounding boxes serialize to arrays, so values are wrapped in a { v : ... } document.
        private static byte[] ToWrappedBson(IBsonSerializer serializer, object value)
        {
            using var stream = new MemoryStream();
            using (var writer = new BsonBinaryWriter(stream))
            {
                writer.WriteStartDocument();
                writer.WriteName("v");
                serializer.Serialize(BsonSerializationContext.CreateRoot(writer), value);
                writer.WriteEndDocument();
            }

            return stream.ToArray();
        }

        private static object FromWrappedBson(IBsonSerializer serializer, byte[] bytes)
        {
            using var reader = new BsonBinaryReader(new MemoryStream(bytes));
            reader.ReadStartDocument();
            reader.ReadName("v");
            var value = serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader));
            reader.ReadEndDocument();
            return value;
        }

        // ---- object, geometry and feature serializers ----

        // Every T5 serializer derives from ClassSerializerBase<TValue> and is closed over GeoJson2DGeographicCoordinates
        // (the base-type flags are read on the open definition). The last two rows are the discriminator dispatchers.
        public static IEnumerable<object[]> ObjectGeometryAndFeatureSerializerTypes() => new[]
        {
            new object[] { typeof(GeoJsonPointSerializer<Geographic>), typeof(GeoJsonPoint<Geographic>) },
            new object[] { typeof(GeoJsonLineStringSerializer<Geographic>), typeof(GeoJsonLineString<Geographic>) },
            new object[] { typeof(GeoJsonPolygonSerializer<Geographic>), typeof(GeoJsonPolygon<Geographic>) },
            new object[] { typeof(GeoJsonMultiPointSerializer<Geographic>), typeof(GeoJsonMultiPoint<Geographic>) },
            new object[] { typeof(GeoJsonMultiLineStringSerializer<Geographic>), typeof(GeoJsonMultiLineString<Geographic>) },
            new object[] { typeof(GeoJsonMultiPolygonSerializer<Geographic>), typeof(GeoJsonMultiPolygon<Geographic>) },
            new object[] { typeof(GeoJsonGeometryCollectionSerializer<Geographic>), typeof(GeoJsonGeometryCollection<Geographic>) },
            new object[] { typeof(GeoJsonFeatureSerializer<Geographic>), typeof(GeoJsonFeature<Geographic>) },
            new object[] { typeof(GeoJsonFeatureCollectionSerializer<Geographic>), typeof(GeoJsonFeatureCollection<Geographic>) },
            new object[] { typeof(GeoJsonGeometrySerializer<Geographic>), typeof(GeoJsonGeometry<Geographic>) },
            new object[] { typeof(GeoJsonObjectSerializer<Geographic>), typeof(GeoJsonObject<Geographic>) },
        };

        [Theory]
        [MemberData(nameof(ObjectGeometryAndFeatureSerializerTypes))]
        public void Object_geometry_and_feature_serializers_should_declare_a_nullable_value_type_argument(Type serializerType, Type valueType)
        {
            AssertClassSerializerWithNullableValueType(serializerType, valueType);
        }

        [Fact]
        public void GeoJsonObjectSerializerHelper_should_require_its_arguments()
        {
            var type = typeof(GeoJsonObjectSerializerHelper<Geographic>);
            type.IsPublic.Should().BeTrue();
            type.BaseType.Should().Be(typeof(SerializerHelper));

            var ctor = Constructor(type, typeof(string), typeof(SerializerHelper.Member[]));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull, "every creator passes a GeoJSON type name literal");
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull, "Enumerable.Concat throws for a null array");
            Param(ctor, 1).ElementType.WriteState.Should().Be(NullabilityState.NotNull, "each member's Flag is read");
            var internalCtor = Constructor(type, typeof(IBsonSerializationDomain), typeof(string), typeof(SerializerHelper.Member[]));
            internalCtor.IsAssembly.Should().BeTrue();
            Param(internalCtor, 0).WriteState.Should().Be(NullabilityState.NotNull, "the serialization domain is dereferenced");
            Param(internalCtor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(internalCtor, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Param(internalCtor, 2).ElementType.WriteState.Should().Be(NullabilityState.NotNull);

            var deserializeBaseMember = Method(type, nameof(GeoJsonObjectSerializerHelper<Geographic>.DeserializeBaseMember), typeof(BsonDeserializationContext), typeof(string), typeof(long), typeof(GeoJsonObjectArgs<Geographic>));
            Param(deserializeBaseMember, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(deserializeBaseMember, 1).WriteState.Should().Be(NullabilityState.NotNull, "extra members are stored under the element name");
            Param(deserializeBaseMember, 3).WriteState.Should().Be(NullabilityState.NotNull, "args is dereferenced");

            // value (typed as the method type parameter TValue : GeoJsonObject<TCoordinates>) is not asserted: like bare
            // TCoordinates it reads Unknown on some TFMs; its non-nullness comes from the constraint and the zero-warning build
            var serializeMembers = type.GetMethods().Single(m => m.Name == nameof(GeoJsonObjectSerializerHelper<Geographic>.SerializeMembers));
            Param(serializeMembers, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serializeMembers, 2).WriteState.Should().Be(NullabilityState.NotNull, "the delegate is invoked");

            // behavior (unchanged): a null member array throws, a null type name is stored without a guard
            Record.Exception(() => new GeoJsonObjectSerializerHelper<Geographic>("Point", null)).Should().BeOfType<ArgumentNullException>();
            Record.Exception(() => new GeoJsonObjectSerializerHelper<Geographic>("Point", new SerializerHelper.Member[] { null })).Should().BeOfType<NullReferenceException>();
            Record.Exception(() => new GeoJsonObjectSerializerHelper<Geographic>(null, new SerializerHelper.Member("coordinates", 16))).Should().BeNull();
        }

        [Fact]
        public void GeoJsonObjectSerializerHelper_should_populate_args_only_for_present_members()
        {
            // absent bbox/crs/extra members leave the args null (ExtraMembers stays null, not an empty document)
            var args = DeserializeBaseMembers("{ type : 'Point', coordinates : [1.0, 2.0] }");
            args.BoundingBox.Should().BeNull();
            args.CoordinateReferenceSystem.Should().BeNull();
            args.ExtraMembers.Should().BeNull();

            // BSON null bbox/crs deserialize to null through the ClassSerializerBase-derived serializers
            args = DeserializeBaseMembers("{ type : 'Point', bbox : null, crs : null, coordinates : [1.0, 2.0] }");
            args.BoundingBox.Should().BeNull();
            args.CoordinateReferenceSystem.Should().BeNull();
            args.ExtraMembers.Should().BeNull();

            args = DeserializeBaseMembers("{ type : 'Point', bbox : [0.0, 0.0, 1.0, 2.0], crs : { type : 'name', properties : { name : 'EPSG:4326' } }, coordinates : [1.0, 2.0], x : 1, y : null }");
            args.BoundingBox.Min.Should().Be(Position(0, 0));
            args.BoundingBox.Max.Should().Be(Position(1, 2));
            args.CoordinateReferenceSystem.Should().BeOfType<GeoJsonNamedCoordinateReferenceSystem>().Which.Name.Should().Be("EPSG:4326");
            args.ExtraMembers.Should().Be(new BsonDocument { { "x", 1 }, { "y", BsonNull.Value } });

            var exception = Record.Exception(() => DeserializeBaseMembers("{ type : 'LineString', coordinates : [1.0, 2.0] }"));
            exception.Should().BeOfType<FormatException>().Which.Message.Should().Be("Invalid GeoJson type: 'LineString'. Expected: 'Point'.");
        }

        private static GeoJsonObjectArgs<Geographic> DeserializeBaseMembers(string json)
        {
            const long coordinatesFlag = 16;
            var helper = new GeoJsonObjectSerializerHelper<Geographic>("Point", new SerializerHelper.Member("coordinates", coordinatesFlag));
            var args = new GeoJsonObjectArgs<Geographic>();
            using var reader = new BsonBinaryReader(new MemoryStream(BsonDocument.Parse(json).ToBson()));
            var context = BsonDeserializationContext.CreateRoot(reader);
            helper.DeserializeMembers(context, (elementName, flag) =>
            {
                if (flag == coordinatesFlag)
                {
                    reader.SkipValue();
                }
                else
                {
                    helper.DeserializeBaseMember(context, elementName, flag, args);
                }
            });
            return args;
        }

        public static IEnumerable<object[]> ObjectGeometryAndFeatureValues()
        {
            const string ring = "[[0.0, 0.0], [1.0, 0.0], [1.0, 1.0], [0.0, 0.0]]";
            const string namedCrs = "{ type : 'name', properties : { name : 'EPSG:4326' } }";
            const string linkedCrs = "{ type : 'link', properties : { href : 'http://example.com/crs', type : 'proj4' } }";
            const string point = "{ type : 'Point', coordinates : [1.0, 2.0] }";
            const string lineString = "{ type : 'LineString', coordinates : [[0.0, 0.0], [1.0, 1.0]] }";
            var lineStringCoordinates = new GeoJsonLineStringCoordinates<Geographic>(new[] { Position(0, 0), Position(1, 1) });
            var polygonCoordinates = new GeoJsonPolygonCoordinates<Geographic>(Ring());
            var boundingBox = new GeoJsonBoundingBox<Geographic>(Position(0, 0), Position(1, 2));
            var pointValue = new GeoJsonPoint<Geographic>(Position(1, 2));
            var lineStringValue = new GeoJsonLineString<Geographic>(lineStringCoordinates);
            var nullGeometryFeature = new GeoJsonFeature<Geographic>((GeoJsonGeometry<Geographic>)null);
            return new[]
            {
                new object[] { new GeoJsonPointSerializer<Geographic>(), pointValue, point },
                new object[]
                {
                    new GeoJsonPointSerializer<Geographic>(),
                    new GeoJsonPoint<Geographic>(new GeoJsonObjectArgs<Geographic> { BoundingBox = boundingBox, CoordinateReferenceSystem = new GeoJsonNamedCoordinateReferenceSystem("EPSG:4326"), ExtraMembers = new BsonDocument { { "x", 1 }, { "y", BsonNull.Value } } }, Position(1, 2)),
                    $"{{ type : 'Point', crs : {namedCrs}, bbox : [0.0, 0.0, 1.0, 2.0], coordinates : [1.0, 2.0], x : 1, y : null }}"
                },
                new object[]
                {
                    new GeoJsonLineStringSerializer<Geographic>(),
                    new GeoJsonLineString<Geographic>(new GeoJsonObjectArgs<Geographic> { CoordinateReferenceSystem = new GeoJsonLinkedCoordinateReferenceSystem("http://example.com/crs", "proj4") }, lineStringCoordinates),
                    $"{{ type : 'LineString', crs : {linkedCrs}, coordinates : [[0.0, 0.0], [1.0, 1.0]] }}"
                },
                new object[] { new GeoJsonPolygonSerializer<Geographic>(), new GeoJsonPolygon<Geographic>(polygonCoordinates), $"{{ type : 'Polygon', coordinates : [{ring}] }}" },
                new object[] { new GeoJsonMultiPointSerializer<Geographic>(), new GeoJsonMultiPoint<Geographic>(new GeoJsonMultiPointCoordinates<Geographic>(new[] { Position(0, 0), Position(1, 1) })), "{ type : 'MultiPoint', coordinates : [[0.0, 0.0], [1.0, 1.0]] }" },
                new object[] { new GeoJsonMultiLineStringSerializer<Geographic>(), new GeoJsonMultiLineString<Geographic>(new GeoJsonMultiLineStringCoordinates<Geographic>(new[] { lineStringCoordinates })), "{ type : 'MultiLineString', coordinates : [[[0.0, 0.0], [1.0, 1.0]]] }" },
                new object[] { new GeoJsonMultiPolygonSerializer<Geographic>(), new GeoJsonMultiPolygon<Geographic>(new GeoJsonMultiPolygonCoordinates<Geographic>(new[] { polygonCoordinates })), $"{{ type : 'MultiPolygon', coordinates : [[{ring}]] }}" },
                new object[]
                {
                    new GeoJsonGeometryCollectionSerializer<Geographic>(),
                    new GeoJsonGeometryCollection<Geographic>(new GeoJsonObjectArgs<Geographic> { ExtraMembers = new BsonDocument("z", "a") }, new GeoJsonGeometry<Geographic>[] { pointValue, lineStringValue }),
                    $"{{ type : 'GeometryCollection', geometries : [{point}, {lineString}], z : 'a' }}"
                },
                new object[]
                {
                    new GeoJsonFeatureSerializer<Geographic>(),
                    new GeoJsonFeature<Geographic>(new GeoJsonFeatureArgs<Geographic> { BoundingBox = boundingBox, Id = 1, Properties = new BsonDocument("name", "a") }, pointValue),
                    $"{{ type : 'Feature', bbox : [0.0, 0.0, 1.0, 2.0], geometry : {point}, id : 1, properties : {{ name : 'a' }} }}"
                },
                new object[] { new GeoJsonFeatureSerializer<Geographic>(), nullGeometryFeature, "{ type : 'Feature', geometry : null }" },
                new object[] { new GeoJsonFeatureSerializer<Geographic>(), new GeoJsonFeature<Geographic>(new GeoJsonFeatureArgs<Geographic> { Id = BsonNull.Value }, null), "{ type : 'Feature', geometry : null, id : null }" },
                new object[]
                {
                    new GeoJsonFeatureCollectionSerializer<Geographic>(),
                    new GeoJsonFeatureCollection<Geographic>(new[] { new GeoJsonFeature<Geographic>(lineStringValue), nullGeometryFeature }),
                    $"{{ type : 'FeatureCollection', features : [{{ type : 'Feature', geometry : {lineString} }}, {{ type : 'Feature', geometry : null }}] }}"
                },
            };
        }

        [Theory]
        [MemberData(nameof(ObjectGeometryAndFeatureValues))]
        public void Object_geometry_and_feature_serializers_should_round_trip_byte_identical_BSON(IBsonSerializer serializer, object value, string expectedJson)
        {
            var expectedBytes = BsonDocument.Parse($"{{ v : {expectedJson} }}").ToBson();

            ToWrappedBson(serializer, value).Should().Equal(expectedBytes);
            var rehydrated = FromWrappedBson(serializer, expectedBytes);
            rehydrated.Should().BeOfType(value.GetType());
            ToWrappedBson(serializer, rehydrated).Should().Equal(expectedBytes);

            // the registry resolves the value's type to the same serializer, and the dispatchers route on "type"
            BsonSerializer.LookupSerializer(value.GetType()).Should().BeOfType(serializer.GetType());
            var dispatchers = value is GeoJsonGeometry<Geographic>
                ? new IBsonSerializer[] { new GeoJsonObjectSerializer<Geographic>(), new GeoJsonGeometrySerializer<Geographic>() }
                : new IBsonSerializer[] { new GeoJsonObjectSerializer<Geographic>() };
            foreach (var dispatcher in dispatchers)
            {
                ToWrappedBson(dispatcher, value).Should().Equal(expectedBytes);
                var dispatched = FromWrappedBson(dispatcher, expectedBytes);
                dispatched.Should().BeOfType(value.GetType());
                ToWrappedBson(dispatcher, dispatched).Should().Equal(expectedBytes);
            }
        }

        [Fact]
        public void GeoJsonFeatureSerializer_should_keep_its_null_geometry_id_and_properties_behavior()
        {
            var serializer = new GeoJsonFeatureSerializer<Geographic>();

            // BSON null geometry and absent id/properties deserialize to null members
            var feature = (GeoJsonFeature<Geographic>)FromWrappedBson(serializer, BsonDocument.Parse("{ v : { type : 'Feature', geometry : null } }").ToBson());
            feature.Geometry.Should().BeNull();
            feature.Id.Should().BeNull();
            feature.Properties.Should().BeNull();
            feature.BoundingBox.Should().BeNull();
            feature.CoordinateReferenceSystem.Should().BeNull();
            feature.ExtraMembers.Should().BeNull();

            // a BSON null id is kept as BsonNull (and written back as null)
            feature = (GeoJsonFeature<Geographic>)FromWrappedBson(serializer, BsonDocument.Parse("{ v : { type : 'Feature', geometry : null, id : null } }").ToBson());
            feature.Id.Should().BeSameAs(BsonNull.Value);

            // a BSON null properties value is rejected by BsonDocumentSerializer (unchanged)
            AssertDeserializeThrows<FormatException>(serializer, "{ type : 'Feature', geometry : null, properties : null }", "Cannot deserialize a 'BsonDocument' from BsonType 'Null'.");

            // C# null id/properties are omitted; a C# null geometry is written as BSON null (the geometry member is required)
            ToWrappedBson(serializer, new GeoJsonFeature<Geographic>(new GeoJsonFeatureArgs<Geographic> { Id = null, Properties = null }, null))
                .Should().Equal(BsonDocument.Parse("{ v : { type : 'Feature', geometry : null } }").ToBson());

            // the geometry is read through the GeoJsonGeometry dispatcher
            feature = (GeoJsonFeature<Geographic>)FromWrappedBson(serializer, BsonDocument.Parse("{ v : { type : 'Feature', geometry : { type : 'MultiPoint', coordinates : [[1.0, 2.0]] } } }").ToBson());
            feature.Geometry.Should().BeOfType<GeoJsonMultiPoint<Geographic>>();
        }

        [Fact]
        public void Object_geometry_and_feature_serializers_should_keep_their_error_behavior()
        {
            // the dispatchers
            AssertDeserializeThrows<FormatException>(new GeoJsonObjectSerializer<Geographic>(), "{ coordinates : [1.0, 2.0] }", "GeoJsonObject is missing the type field.");
            AssertDeserializeThrows<FormatException>(new GeoJsonObjectSerializer<Geographic>(), "{ type : 'Circle' }", "The type field of the GeoJsonObject is not valid: 'Circle'.");
            AssertDeserializeThrows<FormatException>(new GeoJsonGeometrySerializer<Geographic>(), "{ coordinates : [1.0, 2.0] }", "GeoJsonGeometry object is missing the type field.");
            AssertDeserializeThrows<FormatException>(new GeoJsonGeometrySerializer<Geographic>(), "{ type : 'Circle' }", "The type field of the GeoJsonGeometry is not valid: 'Circle'.");
            AssertDeserializeThrows<FormatException>(new GeoJsonGeometrySerializer<Geographic>(), "{ type : 'Feature', geometry : null }", "The type field of the GeoJsonGeometry is not valid: 'Feature'.");

            // the concrete serializers: wrong or missing type, missing required members
            AssertDeserializeThrows<FormatException>(new GeoJsonPointSerializer<Geographic>(), "{ type : 'LineString', coordinates : [1.0, 2.0] }", "Invalid GeoJson type: 'LineString'. Expected: 'Point'.");
            AssertDeserializeThrows<BsonSerializationException>(new GeoJsonPointSerializer<Geographic>(), "{ coordinates : [1.0, 2.0] }", "Missing element: 'type'.");
            AssertDeserializeThrows<BsonSerializationException>(new GeoJsonFeatureSerializer<Geographic>(), "{ type : 'Feature' }", "Missing element: 'geometry'.");
            AssertDeserializeThrows<BsonSerializationException>(new GeoJsonGeometryCollectionSerializer<Geographic>(), "{ type : 'GeometryCollection' }", "Missing element: 'geometries'.");
            AssertDeserializeThrows<BsonSerializationException>(new GeoJsonFeatureCollectionSerializer<Geographic>(), "{ type : 'FeatureCollection' }", "Missing element: 'features'.");

            // the geometry serializers require "coordinates"; a BSON null value reaches the constructor guard
            foreach (var (serializer, type) in new (IBsonSerializer, string)[]
            {
                (new GeoJsonPointSerializer<Geographic>(), "Point"),
                (new GeoJsonLineStringSerializer<Geographic>(), "LineString"),
                (new GeoJsonPolygonSerializer<Geographic>(), "Polygon"),
                (new GeoJsonMultiPointSerializer<Geographic>(), "MultiPoint"),
                (new GeoJsonMultiLineStringSerializer<Geographic>(), "MultiLineString"),
                (new GeoJsonMultiPolygonSerializer<Geographic>(), "MultiPolygon"),
            })
            {
                AssertDeserializeThrows<BsonSerializationException>(serializer, $"{{ type : '{type}' }}", "Missing element: 'coordinates'.");
                var bytes = BsonDocument.Parse($"{{ v : {{ type : '{type}', coordinates : null }} }}").ToBson();
                Record.Exception(() => FromWrappedBson(serializer, bytes)).Should().BeOfType<ArgumentNullException>(type).Which.ParamName.Should().Be("coordinates");
            }

            // the collections always build a list from an array; null elements reach the constructor guard
            Record.Exception(() => FromWrappedBson(new GeoJsonGeometryCollectionSerializer<Geographic>(), BsonDocument.Parse("{ v : { type : 'GeometryCollection', geometries : null } }").ToBson()))
                .Should().BeOfType<InvalidOperationException>();
            Record.Exception(() => FromWrappedBson(new GeoJsonFeatureCollectionSerializer<Geographic>(), BsonDocument.Parse("{ v : { type : 'FeatureCollection', features : null } }").ToBson()))
                .Should().BeOfType<InvalidOperationException>();
            Record.Exception(() => FromWrappedBson(new GeoJsonGeometryCollectionSerializer<Geographic>(), BsonDocument.Parse("{ v : { type : 'GeometryCollection', geometries : [null] } }").ToBson()))
                .Should().BeOfType<ArgumentException>();
            Record.Exception(() => FromWrappedBson(new GeoJsonFeatureCollectionSerializer<Geographic>(), BsonDocument.Parse("{ v : { type : 'FeatureCollection', features : [null] } }").ToBson()))
                .Should().BeOfType<ArgumentException>();

            // an extra member may not shadow a declared member
            var conflicting = new GeoJsonPoint<Geographic>(new GeoJsonObjectArgs<Geographic> { ExtraMembers = new BsonDocument("coordinates", 1) }, Position(1, 2));
            Record.Exception(() => ToWrappedBson(new GeoJsonPointSerializer<Geographic>(), conflicting))
                .Should().BeOfType<BsonSerializationException>().Which.Message.Should().Be("GeoJson Point extra member 'coordinates' conflicts with a member of the same name.");

            // serializer equality (unchanged): structural on the item serializer, constant hash code
            foreach (var type in new[]
            {
                typeof(GeoJsonPointSerializer<Geographic>),
                typeof(GeoJsonLineStringSerializer<Geographic>),
                typeof(GeoJsonPolygonSerializer<Geographic>),
                typeof(GeoJsonMultiPointSerializer<Geographic>),
                typeof(GeoJsonMultiLineStringSerializer<Geographic>),
                typeof(GeoJsonMultiPolygonSerializer<Geographic>),
                typeof(GeoJsonGeometryCollectionSerializer<Geographic>),
                typeof(GeoJsonFeatureSerializer<Geographic>),
                typeof(GeoJsonFeatureCollectionSerializer<Geographic>),
            })
            {
                Method(type, "Equals", typeof(object)).DeclaringType.Should().Be(type);
                var subject = Activator.CreateInstance(type);
                subject.Equals(null).Should().BeFalse(type.Name);
                subject.Equals(subject).Should().BeTrue(type.Name);
                subject.Equals(Activator.CreateInstance(type)).Should().BeTrue(type.Name);
                subject.Equals(new GeoJson2DCoordinatesSerializer()).Should().BeFalse(type.Name);
                subject.GetHashCode().Should().Be(0, type.Name);
            }
        }
    }
}
#endif
