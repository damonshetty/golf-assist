<?php
/**
 * Listing facts export for "Ask about this course" (DirectoryKit.Answers). Read-only.
 *
 *   wp eval-file tools/listing-check/export-facts.php <out.json>
 *
 * One record per published listing: { id, name, url, facts: [ { key, label, value, source_url, checked_on } ] }.
 * Only stored facts that came from the venue's own site, each with the URL it came from and the date it was read.
 * A fact with no official source URL or no checked date is left out (so it can never be answered).
 * Never exports email addresses, research notes, IPs or owner details. Phone is the club's published business line.
 */
defined( 'ABSPATH' ) || exit( 1 );
$out = (string) ( $args[0] ?? '' );
if ( '' === $out ) {
	WP_CLI::error( 'Usage: wp eval-file export-facts.php <out.json>' );
}
global $wpdb;
$t    = $wpdb->prefix . 'geodir_gd_place_detail';
$rows = $wpdb->get_results( "SELECT * FROM {$t} WHERE post_status = 'publish' ORDER BY post_id", ARRAY_A ); // phpcs:ignore
$iso  = function ( $s ) { return preg_match( '/(\d{4}-\d\d-\d\d)/', (string) $s, $m ) ? $m[1] : ''; };
$money = function ( $v ) {
	if ( null === $v || '' === $v || ! is_numeric( $v ) ) {
		return '';
	}
	$f = (float) $v;
	return $f <= 0 ? 'free' : '£' . ( floor( $f ) == $f ? number_format( $f, 0 ) : number_format( $f, 2 ) );
};
$access = array(
	'visitors_welcome'   => 'Visitors welcome',
	'visitors_some_days' => 'Visitors on set days or times only',
	'pay_and_play'       => 'Pay and play: no membership needed',
	'members_only'       => 'Members and their guests only',
	'introduction'       => 'Visitors by introduction only',
);
$list = array();
foreach ( $rows as $r ) {
	$official = 'official_site' === ( $r['source_type'] ?? '' );
	$src      = (string) ( $r['source_url'] ?: $r['website'] );
	$chk      = $iso( $r['last_checked'] );
	$psrc     = (string) ( $r['prices_url'] ?: $src );
	$pchk     = $iso( $r['prices_checked'] ) ?: $chk;
	$facts    = array();
	$add      = function ( $key, $label, $value, $url = null, $date = null ) use ( &$facts, $src, $chk ) {
		$value = trim( wp_strip_all_tags( (string) $value ) );
		$url   = (string) ( $url ?? $src );
		$date  = (string) ( $date ?? $chk );
		if ( '' === $value || '' === $url || '' === $date || ! preg_match( '#^https?://#', $url ) ) {
			return;
		}
		$facts[] = array( 'key' => $key, 'label' => $label, 'value' => $value, 'source_url' => $url, 'checked_on' => $date );
	};
	if ( ! $official ) {
		continue; // nothing is answerable from a non-official source
	}
	$open = 'open' === ( $r['course_status'] ?: 'open' );
	$add( 'status', 'Status', $open ? 'Open' : ucfirst( str_replace( '_', ' ', (string) $r['course_status'] ) ) );
	if ( $open ) {
		foreach ( array(
			'green_fee_from'     => 'Green fee from',
			'green_fee_9'        => '9 holes',
			'green_fee_weekday'  => '18 holes, weekday',
			'green_fee_weekend'  => '18 holes, weekend',
			'green_fee_twilight' => 'Twilight',
			'green_fee_junior'   => 'Junior',
		) as $k => $label ) {
			$m = $money( $r[ $k ] );
			if ( '' !== $m ) {
				$covers = 'green_fee_from' === $k ? trim( (string) $r['green_fee_from_covers'] ) : '';
				$add( 'fee', $label, $m . ( '' !== $covers ? ' (' . $covers . ')' : '' ), $psrc, $pchk );
			}
		}
		$add( 'fee_season', 'Price list', $r['price_season'], $psrc, $pchk );
		$add( 'fee_details', 'Price details', $r['price_notes'], $psrc, $pchk );
	}
	$add( 'access', 'Visitors', $access[ $r['access_type'] ] ?? '' );
	$add( 'visitor_times', 'Visitor times', $r['visitor_times'] );
	$add( 'visitor_rules', 'Visitor rules', $r['visitor_rules'] );
	$hc = (string) $r['handicap_certificate'];
	$add( 'handicap', 'Handicap certificate', in_array( $hc, array( 'yes', 'required' ), true ) ? 'Required' : ( in_array( $hc, array( 'no', 'not_required' ), true ) ? 'Not required' : str_replace( '_', ' ', $hc ) ) );
	$add( 'handicap', 'Handicap limit', $r['handicap_limit'] );
	$add( 'dress_code', 'Dress code', $r['dress_code'] );
	$add( 'holes', 'Holes', str_replace( ',', ' and ', (string) $r['holes'] ) );
	$add( 'par', 'Par', $r['par'] );
	$add( 'yardage', 'Length', $r['yardage'] ? $r['yardage'] . ( preg_match( '/yards/i', $r['yardage'] ) ? '' : ' yards' ) : '' );
	$hire = array_filter( array_map( 'trim', explode( ',', (string) $r['hire'] ) ) );
	$hl   = array( 'buggies' => 'buggies', 'trolleys' => 'trolleys', 'clubs' => 'clubs' );
	$add( 'hire', 'Hire', $hire ? 'For hire: ' . implode( ', ', array_map( function ( $h ) use ( $hl ) { return $hl[ $h ] ?? str_replace( '_', ' ', $h ); }, $hire ) ) : '' );
	$add( 'hire', 'Hire details', $r['hire_notes'] );
	$pr = array_filter( array_map( 'trim', explode( ',', (string) $r['practice'] ) ) );
	$add( 'practice', 'Practice', $pr ? implode( ', ', array_map( function ( $p ) { return ucfirst( str_replace( '_', ' ', $p ) ); }, $pr ) ) : '' );
	foreach ( array( 'bar_food' => 'Bar / food', 'pro_shop' => 'Pro shop', 'lessons' => 'Lessons', 'accommodation' => 'Places to stay on site', 'disabled_access' => 'Disabled access' ) as $k => $label ) {
		if ( 'yes' === ( $r[ $k ] ?? '' ) ) {
			$add( 'facilities', $label, 'Yes' );
		}
	}
	$add( 'booking', 'Book a tee time', $r['booking_url'] );
	$add( 'opening', 'Opening hours', $r['open_hours'] );
	$addr = function_exists( 'dirs_addr_join' ) ? dirs_addr_join( array( $r['street'], $r['city'], $r['county'] ?: $r['region'] ) ) : implode( ', ', array_filter( array( $r['street'], $r['city'] ) ) );
	$add( 'address', 'Address', trim( $addr . ' ' . $r['zip'] ) );
	$add( 'phone', 'Phone', $r['phone'] );
	$add( 'website', 'Website', $r['website'] );
	if ( preg_match( '#^(https?://\S+)\s*\((\d{4}-\d\d-\d\d)\)#', (string) $r['junior_source'], $js ) ) {
		$add( 'juniors', 'Juniors', $r['junior_policy'], $js[1], $js[2] );
	}
	$list[] = array( 'id' => (string) $r['post_id'], 'name' => html_entity_decode( $r['post_title'], ENT_QUOTES ), 'url' => get_permalink( (int) $r['post_id'] ), 'facts' => $facts );
}
$doc = array( 'meta' => array( 'site_name' => (string) get_option( 'blogname' ), 'generated' => gmdate( 'Y-m-d' ), 'count' => count( $list ) ), 'listings' => $list );
file_put_contents( $out, wp_json_encode( $doc, JSON_PRETTY_PRINT | JSON_UNESCAPED_SLASHES | JSON_UNESCAPED_UNICODE ) . "\n" );
WP_CLI::success( count( $list ) . " listings -> {$out}" );
